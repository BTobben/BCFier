using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Bcfier.OpenBim.Revit2024
{
    // Pure policy, shared by preflight, export and smoke tests.
    public sealed class ExportPreference
    {
        public string Scope { get; set; }
        public string ViewUniqueId { get; set; }
        public bool ExcludeCad { get; set; } = true;
        public string IfcSetupKey { get; set; }
    }

    public sealed class CandidateCount
    {
        public string Name { get; set; }
        public int Count { get; set; }
    }

    internal static class ExportPolicy
    {
        internal static CandidateCount[] Counts(IEnumerable<DiagnosticElement> elements, Func<DiagnosticElement, string> key) =>
            elements.GroupBy(key).Select(g => new CandidateCount { Name = g.Key, Count = g.Count() })
                .OrderByDescending(g => g.Count).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToArray();

        // Never allow an empty list: an empty exporter option could mean full-model export.
        internal static KeyValuePair<string, string> IdOption(IEnumerable<long> ids)
        {
            if (ids == null) throw new ArgumentNullException(nameof(ids));
            var ordered = ids.Distinct().OrderBy(id => id).ToArray();
            if (ordered.Length == 0 || ordered.Any(id => id <= 0))
                throw new ArgumentException("Direct IFC export requires at least one valid positive Element ID.");
            return new KeyValuePair<string, string>(ordered.Length == 1 ? "SingleElement" : "ElementsForExport",
                string.Join(";", ordered.Select(id => id.ToString(CultureInfo.InvariantCulture))));
        }

        internal static long[] EligibleIds(IEnumerable<long> scope, IEnumerable<long> cadIds, bool excludeCad)
        {
            var set = new HashSet<long>(scope);
            if (excludeCad) set.ExceptWith(cadIds);
            return set.OrderBy(id => id).ToArray();
        }

        // -1 = no valid selection; 0 = deliberately selected full model; 1..n = existing view.
        internal static int ScopeIndex(ExportPreference saved, string activeViewUniqueId, string[] validViewIds)
        {
            if (saved != null)
            {
                if (saved.Scope == "Full model") return 0;
                if (saved.Scope == "Coordination view" && !string.IsNullOrEmpty(saved.ViewUniqueId))
                {
                    int remembered = Array.IndexOf(validViewIds, saved.ViewUniqueId);
                    return remembered < 0 ? -1 : remembered + 1;
                }
                return -1;
            }
            int active = string.IsNullOrEmpty(activeViewUniqueId) ? -1 : Array.IndexOf(validViewIds, activeViewUniqueId);
            return active < 0 ? -1 : active + 1;
        }

        internal static string PreferencePath(string root, string hostIdentity, string hostPath)
        {
            if (string.IsNullOrWhiteSpace(hostPath) || string.IsNullOrWhiteSpace(hostIdentity)) return null;
            return Path.Combine(root, "ExportPreferences", NativeIfcCache.Key(hostIdentity, hostPath) + ".json");
        }

        internal static ExportPreference ReadPreference(string root, string identity, string path)
        {
            var file = PreferencePath(root, identity, path);
            if (file == null || !File.Exists(file)) return null;
            try
            {
                var value = Json.Create().Deserialize<ExportPreference>(File.ReadAllText(file));
                return value != null && (value.Scope == "Full model" ||
                    (value.Scope == "Coordination view" && !string.IsNullOrWhiteSpace(value.ViewUniqueId))) ? value : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException)
            { return null; }
        }

        internal static bool SavePreference(string root, string identity, string path, ExportPreference preference)
        {
            if (preference == null || (preference.Scope != "Full model" &&
                (preference.Scope != "Coordination view" || string.IsNullOrWhiteSpace(preference.ViewUniqueId))))
                throw new ArgumentException("Choose a valid export scope first.");
            var file = PreferencePath(root, identity, path);
            if (file == null) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, Json.Create().Serialize(preference));
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
                return true;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
