using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Bcfier.OpenBim.Revit2024
{
    // Data-only source resolution: never modify or re-export a linked IFC/cache.
    internal static class IfcLinkSources
    {
        internal static bool IsIfc(string path) => Ends(path, ".ifc") || Ends(path, ".ifczip");
        internal static bool IsCache(string path) => Ends(path, ".ifc.rvt") || Ends(path, ".ifczip.rvt");
        private static bool Ends(string value, string suffix) =>
            !string.IsNullOrWhiteSpace(value) && value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

        internal static string LocalPath(string host, string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || path.Contains("://")) return null;
                if (!Path.IsPathRooted(path))
                {
                    if (string.IsNullOrWhiteSpace(host) || host.Contains("://") || !Path.IsPathRooted(host))
                        return null;
                    path = Path.Combine(Path.GetDirectoryName(host), path);
                }
                var full = Path.GetFullPath(path);
                return File.Exists(full) ? full : null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException ||
                ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            { return null; }
        }

        internal static string Classify(LinkRecord link)
        {
            var hints = link.PathHints ?? new string[0];
            if (hints.Any(h => IsIfc(h) || IsCache(h) || Ends(h, ".ifcxml") || Ends(h, ".ifcxml.rvt")) ||
                IsIfc(link.TypeName) || IsCache(link.TypeName) || Ends(link.TypeName, ".ifcxml") || Ends(link.TypeName, ".ifcxml.rvt"))
                return "linked-ifc";
            if (link.NativeDocumentKnown || hints.Any(h => Ends(h, ".rvt")) || Ends(link.TypeName, ".rvt")) return "native-rvt";
            return "unknown";
        }

        internal static void Resolve(string host, LinkRecord link)
        {
            link.OriginalKind = Classify(link);
            link.Kind = "unresolved";
            if (!link.Loaded || link.Nested)
            {
                link.SourceResolution = "Not in transfer: unloaded or nested link.";
                return;
            }
            if (link.OriginalKind == "native-rvt")
            {
                link.Kind = "native-rvt";
                link.SourceResolution = "Native RVT: select a separately exported IFC of the loaded revision.";
                return;
            }

            var hints = link.PathHints ?? new string[0];
            var caches = hints.Where(IsCache).Select(h => LocalPath(host, h)).Where(p => p != null)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (caches.Length == 1)
            {
                link.CachePath = caches[0];
                link.CacheLastWriteUtc = File.GetLastWriteTimeUtc(caches[0]).ToString("o");
            }
            var explicitPaths = hints.Where(IsIfc).Select(h => LocalPath(host, h)).Where(p => p != null)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var inferred = hints.Where(IsCache).Select(h => LocalPath(host, h.Substring(0, h.Length - 4)))
                .Where(p => p != null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            link.SourceCandidateNeedsReview = explicitPaths.Length > 0 || inferred.Length > 0;
            // Prefer a resolvable, explicit IFC reference. If another distinct explicit reference is
            // present, or cache siblings are ambiguous, require the user to choose.
            if (explicitPaths.Length == 1)
                Assign(host, link, explicitPaths[0], "Explicit IFC reference", false);
            else if (explicitPaths.Length > 1)
                link.SourceResolution = "Multiple explicit IFC paths; select the loaded revision.";
            else if (inferred.Length == 1)
                Assign(host, link, inferred[0], "Cache sibling (strip .rvt)", false);
            else if (inferred.Length > 1)
                link.SourceResolution = "Multiple IFC cache siblings; select the loaded revision.";
            else
                link.SourceResolution = "Original IFC not accessible; select the loaded source file.";
        }

        internal static bool Assign(string host, LinkRecord link, string path, string provenance, bool manual, bool generatedNative = false)
        {
            var local = LocalPath(host, path);
            // Do not change the previously validated path when a manual selection fails.
            string error = null;
            try
            {
                if (!link.Loaded || link.Nested) throw new InvalidOperationException("Link is not a loaded direct instance.");
                if (!IsIfc(local)) throw new InvalidOperationException("Select an existing .ifc or .ifczip file, never an RVT cache.");
                var before = new FileInfo(local);
                if (before.Length == 0) throw new InvalidOperationException("The selected IFC is empty.");
                string timestamp = before.LastWriteTimeUtc.ToString("o");
                long bytes = before.Length;
                // Timestamp comparison is only a stale-revision warning/blocker, not proof of cache parity.
                if (link.OriginalKind != "native-rvt" && link.CachePath != null &&
                    File.Exists(link.CachePath) && before.LastWriteTimeUtc > File.GetLastWriteTimeUtc(link.CachePath))
                    throw new InvalidOperationException("Source is newer than Revit's IFC cache. Reload the link or select the archived loaded revision.");
                var controls = (link.Controls ?? new List<ControlElement>()).Where(c => IfcIdentity.Valid(c.Guid))
                    .Select(c => c.Guid).Distinct(StringComparer.Ordinal).ToArray();
                var scan = IfcSourceControls.Inspect(local, controls, !manual && !generatedNative);
                var confirmed = scan.Confirmed;
                // Revit's derived IFC cache can have generated identities absent from the source.
                // Require a substantial exact match rather than 100%: at least four and at
                // least two-thirds of distinct valid candidates. Unknown GUIDs never contribute to
                // the placement fit. This is a source plausibility guard, not a revision proof.
                bool exactNativeProvenance = generatedNative && link.OriginalKind == "native-rvt";
                if (confirmed.Count < 4 || (!exactNativeProvenance && confirmed.Count * 3 < controls.Length * 2))
                    throw new InvalidOperationException("Source GUID sample: " + confirmed.Count + "/" + controls.Length +
                        (exactNativeProvenance ? " matched; need at least four." :
                        " matched; need at least four and at least two-thirds of sampled GUIDs."));
                var missing = controls.Where(g => !confirmed.Contains(g)).OrderBy(g => g, StringComparer.Ordinal).ToArray();
                RigidPlacement.Fit(link.Controls.Where(c => confirmed.Contains(c.Guid))
                    .Select(c => new PointPair { From = c.HostCenterMetres, To = c.HostCenterMetres }).ToList());
                string digest = scan.Sha256;
                var after = new FileInfo(local);
                if (!after.Exists || after.Length != bytes || after.LastWriteTimeUtc.ToString("o") != timestamp)
                    throw new IOException("IFC changed while inspecting the source.");
                link.Kind = "ifc";
                link.SourcePath = local;
                link.SourceBytes = bytes;
                link.SourceLastWriteUtc = timestamp;
                link.Sha256 = digest;
                link.SourceScanMemoized = scan.FromMemo;
                link.ConfirmedSourceControls = confirmed.Count;
                link.SourceSampleCount = controls.Length;
                link.MissingSourceControlGuids = missing;
                link.SourceResolution = provenance + "; " + confirmed.Count + "/" + controls.Length +
                    " sampled GUIDs match" + (missing.Length == 0 ? "." : "; " + missing.Length +
                    " absent GUID(s) excluded from alignment.") + " Loaded revision must still be confirmed." +
                    (scan.FromMemo ? " Preliminary source scan reused; bytes will be rechecked before export." : "");
                link.SourceError = null;
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is IOException ||
                ex is InvalidDataException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException ||
                ex is System.Security.SecurityException)
            {
                error = ex.Message;
            }
            link.SourceError = error;
            if (!manual || link.Kind != "ifc") link.SourceResolution = provenance + ": " + error;
            return false;
        }

        internal static string Digest(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }
    }
}
