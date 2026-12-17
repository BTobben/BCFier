using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Globalization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.IFC;

namespace Bcfier.OpenBim.Revit2024
{
    internal static class NativeRvtExport
    {
        // Conservative cache lifetime: within the same Revit process only. No disk timestamps
        // or assumptions about a newer central/cloud revision. Export the actual loaded link.
        private static readonly string Session = Guid.NewGuid().ToString("N");
        private const string Profile = "native-ifc4rv-internal-full-last-phase-2d-off-v2";

        private static Phase LastPhase(Document doc) => doc.Phases.Cast<Phase>().LastOrDefault();

        private static string Identity(Document doc) =>
            NativeIfcCache.Key(doc.ProjectInformation.UniqueId, doc.PathName, doc.Title);

        private static string Revision(Document doc)
        {
            using (var version = Document.GetDocumentVersion(doc))
                return version.VersionGUID.ToString("D") + ":" + version.NumberOfSaves.ToString(CultureInfo.InvariantCulture);
        }

        private static string CacheKey(Document doc, string identity, string revision, bool excludeCad)
        {
            try
            {
                if (doc.IsModified || string.IsNullOrEmpty(revision) || revision.StartsWith(Guid.Empty.ToString("D")))
                    return null;
                var worksets = doc.IsWorkshared
                    ? new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).ToWorksets()
                        .Select(w => w.Id.IntegerValue.ToString(CultureInfo.InvariantCulture) + ":" + w.IsOpen)
                        .OrderBy(x => x, StringComparer.Ordinal).ToArray()
                    : new string[0];
                var exporter = AppDomain.CurrentDomain.GetAssemblies()
                    .Where(a => a.GetName().Name.IndexOf("IFC", StringComparison.OrdinalIgnoreCase) >= 0)
                    .Select(a => a.FullName + ":" + a.ManifestModule.ModuleVersionId).OrderBy(n => n).ToArray();
                return NativeIfcCache.Key(Session, Profile, excludeCad.ToString(), identity, revision,
                    doc.Application.VersionBuild, LastPhase(doc)?.UniqueId, doc.ActiveProjectLocation?.UniqueId,
                    string.Join("|", worksets), string.Join("|", exporter));
            }
            catch (Exception) { return null; } // unknown revision/load state: re-export, do not guess the cache
        }

        internal static void Plan(Document host, Document linked, LinkRecord link, bool excludeCad)
        {
            if (linked == null || !linked.IsLinked || !link.Loaded || link.Nested || link.OriginalKind != "native-rvt")
                return;
            try
            {
                // Never leave an old auto-export marked ready after a policy change/failure.
                link.Kind = "native-rvt";
                link.SourcePath = null;
                link.Sha256 = null;
                link.SourceBytes = null;
                link.SourceLastWriteUtc = null;
                link.ConfirmedSourceControls = 0;
                link.SourceSampleCount = 0;
                link.MissingSourceControlGuids = null;
                link.NativeExcludeCad = excludeCad;
                link.NativeExcludedCadCount = 0;
                link.NativeModelIdentity = Identity(linked);
                link.NativeExportPhase = LastPhase(linked)?.Name ?? "(exporter default)";
                try { link.NativeRevision = Revision(linked); } catch (Exception) { link.NativeRevision = null; }
                var controls = link.Controls ?? new List<ControlElement>();
                RigidPlacement.Fit(controls.Select(c => new PointPair { From = c.HostCenterMetres, To = c.HostCenterMetres }).ToList());
                link.NativeCacheKey = CacheKey(linked, link.NativeModelIdentity, link.NativeRevision, excludeCad);
                var cached = NativeIfcCache.Read(LocalSettings.Root, link.NativeCacheKey);
                if (cached != null && IfcLinkSources.Assign(host.PathName, link, cached.Path,
                    "Verified native RVT export cache", false, true) && link.Sha256 == cached.Sha256)
                {
                    link.NativeExportState = "Reuse cached native IFC";
                    return;
                }
                // Cache corruption/mismatch must not leave the link marked as ready.
                link.Kind = "native-rvt-export";
                link.SourcePath = null;
                link.SourceBytes = null;
                link.SourceLastWriteUtc = null;
                link.Sha256 = null;
                link.ConfirmedSourceControls = 0;
                link.SourceSampleCount = 0;
                link.MissingSourceControlGuids = null;
                link.NativeExportState = "Pending automatic export";
                link.SourceResolution = "Export loaded RVT separately, full model; CAD " + (excludeCad ? "excluded" : "allowed") + "; phase: " + link.NativeExportPhase;
                link.SourceError = null;
            }
            catch (Exception ex)
            {
                link.Kind = "native-rvt";
                link.NativeExportState = "Cannot plan automatic export";
                link.SourceResolution = "Native RVT preflight failed: " + ex.Message;
            }
        }

        internal static void Execute(Document host, CoordinationPackage package)
        {
            foreach (var link in package.Links.Where(l => l.Kind == "native-rvt-export").ToArray())
            {
                var instance = host.GetElement(link.InstanceUniqueId) as RevitLinkInstance;
                var linked = instance?.GetLinkDocument();
                if (linked == null || !linked.IsLinked || linked.IsModifiable || host.IsModifiable ||
                    link.NativeModelIdentity != Identity(linked) || link.NativeExcludeCad != package.ExcludeCad)
                    throw new InvalidOperationException("Native RVT link changed or is no longer available: " + link.InstanceName);
                // No save, reload, open, unload or copy of any RVT. Work on the live linked document.
                string before = null;
                try { before = Revision(linked); } catch (Exception) { }
                if (link.NativeRevision != null && before != link.NativeRevision)
                    throw new InvalidOperationException("Loaded native RVT revision changed since preflight: " + link.InstanceName);
                var invalid = Path.GetInvalidFileNameChars();
                var stem = new string((linked.Title ?? "RVT").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
                if (stem.Length > 70) stem = stem.Substring(0, 70);
                if (string.IsNullOrWhiteSpace(stem)) stem = "RVT";
                var file = "native-" + stem + "-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ".ifc";
                string target = Path.Combine(package.DirectoryPath, file);
                link.NativeExportState = "Exporting loaded native RVT";
                package.ExportStatus = "Native RVT IFC export started: " + link.InstanceName + " → " + target;
                package.WriteManifest();
                try
                {
                    var candidates = ExportCandidates.Inspect(linked, null, link.NativeExcludeCad);
                    candidates.Validate();
                    link.NativeExcludedCadCount = candidates.ExcludedCadIds.Length;
                    candidates.Write(package.DirectoryPath, Path.GetFileNameWithoutExtension(file));
                    package.WriteManifest();
                    using (var options = new IFCExportOptions())
                    {
                        options.FileVersion = IFCVersion.IFC4RV;
                        options.FilterViewId = ElementId.InvalidElementId;
                        options.AddOption("SitePlacement", "Internal");
                        // Export in the link's own coordinate system, not an instance-specific
                        // host placement; the existing verified alignment handles the transform.
                        options.AddOption("ExportingLinks", "DontExport");
                        options.AddOption("ExportLinkedFiles", "DontExport");
                        options.AddOption("VisibleElementsOfCurrentView", "false");
                        options.AddOption("StoreIFCGUID", "false");
                        options.AddOption("Export2DElements", "false");
                        ExportCandidates.ApplyIds(options, candidates.ExplicitIds);
                        options.AddOption("ExportIFCCommonPropertySets", "true");
                        var phase = LastPhase(linked);
                        if (phase != null) options.AddOption("ActivePhaseId", phase.Id.Value.ToString(CultureInfo.InvariantCulture));
                        bool success;
                        using (var exportScope = new IFCLinkDocumentExportScope(linked))
                            using (var progress = ExportProgress.Begin(Path.Combine(package.DirectoryPath, "export-progress.log"), "native RVT: " + link.InstanceName))
                            { success = linked.Export(package.DirectoryPath, file, options); progress.Completed(success); }
                        if (!success || !File.Exists(target) || new FileInfo(target).Length == 0)
                            throw new IOException("Revit did not produce the native link IFC.");
                    }
                    ExportCandidates.CheckExcludedCad(linked, target, candidates.ExcludedCadIds,
                        Path.Combine(package.DirectoryPath, Path.GetFileNameWithoutExtension(file) + "-cad-check.txt"));
                    if (before != null && Revision(linked) != before)
                        throw new InvalidOperationException("Loaded link revision changed during export; result not trusted.");
                    if (!IfcLinkSources.Assign(host.PathName, link, target, "Exported from loaded native RVT", false, true))
                        throw new InvalidOperationException("Generated IFC could not be verified: " + link.SourceError);
                    link.NativeExportState = "Exported and source verified";
                    // Exporter assemblies may have loaded on first use; recalculate the fingerprint.
                    link.NativeCacheKey = CacheKey(linked, link.NativeModelIdentity, before, link.NativeExcludeCad);
                    if (link.NativeCacheKey != null)
                    {
                        try { NativeIfcCache.Save(LocalSettings.Root, link.NativeCacheKey, target, link.Sha256); }
                        catch (Exception ex) { link.NativeExportState += "; cache index not written: " + ex.Message; }
                    }
                    package.ExportStatus = "Native RVT export completed: " + link.InstanceName;
                }
                catch (Exception ex)
                {
                    link.Kind = "native-rvt";
                    link.NativeExportState = "Automatic export failed: " + ex.Message;
                    package.ExportStatus = link.NativeExportState;
                    throw new InvalidOperationException("Native RVT export failed for " + link.InstanceName +
                        ". No model transfer started. You can supply a separate IFC in preflight.\n" + ex.Message +
                        "\nInventory: " + package.DirectoryPath, ex);
                }
                finally { package.WriteManifest(); }
            }
        }
    }
}
