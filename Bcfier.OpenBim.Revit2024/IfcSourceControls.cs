using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Bcfier.OpenBim.Revit2024
{
    internal sealed class IfcSourceScan
    {
        internal HashSet<string> Confirmed { get; set; }
        internal string Sha256 { get; set; }
        internal bool FromMemo { get; set; }
    }

    internal static class IfcSourceControls
    {
        // IFC STEP entity whose first argument is a compressed GlobalId. Match only
        // candidates from Revit; no full geometry parsing or rewriting of the source.
        private static readonly Regex Root = new Regex(@"#\d+\s*=\s*IFC[A-Z0-9_]+\s*\(\s*'([0-3][0-9A-Za-z_$]{21})'",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private sealed class MemoEntry
        {
            internal DateTime CreatedUtc;
            internal IfcSourceScan Scan;
        }
        private static readonly object MemoLock = new object();
        private static readonly Dictionary<string, MemoEntry> Memo = new Dictionary<string, MemoEntry>(StringComparer.Ordinal);
        private const int MemoLimit = 64;

        internal static HashSet<string> Confirm(string path, IEnumerable<string> guids)
        {
            var needed = Needed(guids);
            if (needed.Count == 0) return needed;
            if (IsZip(path)) return ConfirmZip(path, needed);
            using (var stream = OpenSequential(path)) return Scan(stream, needed, false);
        }

        // On an uncompressed IFC, scan root identities and calculate SHA-256 from the
        // SAME sequential stream. This avoids transferring the full IFC twice over SMB.
        // Metadata-keyed memo is for preliminary inventory only; caller MUST independently
        // verify bytes before export/transfer. Never use memo for the transfer worker.
        internal static IfcSourceScan Inspect(string path, IEnumerable<string> guids, bool allowMemo = false)
        {
            var needed = Needed(guids);
            var before = new FileInfo(path);
            long bytes = before.Length;
            DateTime stamp = before.LastWriteTimeUtc;
            string key = Path.GetFullPath(path).ToUpperInvariant() + "|" + bytes + "|" + stamp.Ticks +
                "|" + string.Join(",", needed.OrderBy(g => g, StringComparer.Ordinal));
            if (allowMemo)
            {
                lock (MemoLock)
                {
                    if (Memo.TryGetValue(key, out var entry) && DateTime.UtcNow - entry.CreatedUtc < TimeSpan.FromMinutes(10))
                        return Copy(entry.Scan, true);
                }
            }

            IfcSourceScan result;
            if (IsZip(path))
            {
                // ZipArchive requires seeking in the compressed container. Hash its actual
                // bytes, not the decompressed IFC. ZIPs are still two separate operations.
                result = new IfcSourceScan { Confirmed = ConfirmZip(path, needed), Sha256 = IfcLinkSources.Digest(path) };
            }
            else
            {
                using (var raw = OpenSequential(path))
                using (var sha = SHA256.Create())
                using (var hashing = new CryptoStream(raw, sha, CryptoStreamMode.Read))
                {
                    var found = Scan(hashing, needed, true);
                    result = new IfcSourceScan { Confirmed = found, Sha256 = BitConverter.ToString(sha.Hash).Replace("-", "") };
                }
            }
            var after = new FileInfo(path);
            if (!after.Exists || after.Length != bytes || after.LastWriteTimeUtc != stamp)
                throw new IOException("IFC changed while inspecting the source.");
            if (allowMemo)
            {
                lock (MemoLock)
                {
                    if (Memo.Count >= MemoLimit)
                        Memo.Remove(Memo.OrderBy(p => p.Value.CreatedUtc).First().Key);
                    Memo[key] = new MemoEntry { CreatedUtc = DateTime.UtcNow, Scan = Copy(result, false) };
                }
            }
            return result;
        }

        private static IfcSourceScan Copy(IfcSourceScan scan, bool memo) =>
            new IfcSourceScan { Confirmed = new HashSet<string>(scan.Confirmed, StringComparer.Ordinal),
                Sha256 = scan.Sha256, FromMemo = memo };
        private static HashSet<string> Needed(IEnumerable<string> guids) =>
            new HashSet<string>(guids.Where(IfcIdentity.Valid), StringComparer.Ordinal);
        private static bool IsZip(string path) => path.EndsWith(".ifczip", StringComparison.OrdinalIgnoreCase);
        private static FileStream OpenSequential(string path) =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);

        private static HashSet<string> ConfirmZip(string path, HashSet<string> needed)
        {
            using (var zip = ZipFile.OpenRead(path))
            {
                var entries = zip.Entries.Where(e => e.FullName.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (entries.Length != 1) throw new InvalidDataException("Expected one IFC in " + Path.GetFileName(path));
                using (var stream = entries[0].Open()) return Scan(stream, needed, false);
            }
        }

        private static HashSet<string> Scan(Stream stream, HashSet<string> needed, bool readToEnd)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            using (var reader = new StreamReader(stream, Encoding.UTF8, true, 262144, true))
            {
                var buffer = new char[262144];
                string tail = "";
                int n;
                while ((readToEnd || found.Count < needed.Count) && (n = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (found.Count == needed.Count) continue; // drain for hash, no further regex work
                    var text = tail + new string(buffer, 0, n);
                    foreach (Match match in Root.Matches(text))
                    {
                        var id = match.Groups[1].Value;
                        if (needed.Contains(id)) found.Add(id);
                        if (found.Count == needed.Count) break;
                    }
                    // Ordinary STEP root headers are short; a bizarre longer header is not
                    // guessed. Unconfirmed controls do not contribute to the alignment fit.
                    tail = text.Substring(Math.Max(0, text.Length - 512));
                }
            }
            return found;
        }
    }
}
