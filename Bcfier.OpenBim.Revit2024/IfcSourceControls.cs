using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Bcfier.OpenBim.Revit2024
{
    internal static class IfcSourceControls
    {
        // IFC STEP entity whose first argument is a compressed GlobalId. Match only
        // candidates from Revit; no full geometry parsing or rewriting of the source.
        private static readonly Regex Root = new Regex(@"#\d+\s*=\s*IFC[A-Z0-9_]+\s*\(\s*'([0-3][0-9A-Za-z_$]{21})'",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        internal static HashSet<string> Confirm(string path, IEnumerable<string> guids)
        {
            var needed = new HashSet<string>(guids.Where(IfcIdentity.Valid), StringComparer.Ordinal);
            if (needed.Count == 0) return needed;
            if (path.EndsWith(".ifczip", StringComparison.OrdinalIgnoreCase))
            {
                using (var zip = ZipFile.OpenRead(path))
                {
                    var entries = zip.Entries.Where(e => e.FullName.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (entries.Length != 1) throw new InvalidDataException("Expected one IFC in " + Path.GetFileName(path));
                    using (var stream = entries[0].Open()) return Scan(stream, needed);
                }
            }
            using (var stream = File.OpenRead(path)) return Scan(stream, needed);
        }

        private static HashSet<string> Scan(Stream stream, HashSet<string> needed)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            using (var reader = new StreamReader(stream, Encoding.UTF8, true, 65536, true))
            {
                var buffer = new char[65536];
                string tail = "";
                int n;
                while (found.Count < needed.Count && (n = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    var text = tail + new string(buffer, 0, n);
                    foreach (System.Text.RegularExpressions.Match match in Root.Matches(text))
                    {
                        var id = match.Groups[1].Value;
                        if (needed.Contains(id)) found.Add(id);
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
