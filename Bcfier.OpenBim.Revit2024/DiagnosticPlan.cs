using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Bcfier.OpenBim.Revit2024
{
    internal sealed class DiagnosticElement
    {
        internal long Id;
        internal bool IsCad;
        internal string UniqueId, Category, Family, Type, Workset, Class;
        internal string FamilyType => Family + " / " + Type;
    }

    internal static class DiagnosticPlan
    {
        internal static long[] ParseIds(string text)
        {
            var ids = new HashSet<long>();
            foreach (var token in (text ?? "").Split(new[] { ',', ';', ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                long id;
                if (!long.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out id) || id <= 0)
                    throw new ArgumentException("Invalid positive Element ID: " + token);
                ids.Add(id);
            }
            return ids.OrderBy(x => x).ToArray();
        }

        internal static long[] Select(IEnumerable<DiagnosticElement> inventory, IEnumerable<long> included,
            IEnumerable<long> excluded, int half)
        {
            var all = new HashSet<long>(inventory.Select(e => e.Id));
            var use = included == null ? new HashSet<long>(all) : new HashSet<long>(included);
            var omit = new HashSet<long>(excluded ?? Enumerable.Empty<long>());
            var unknown = use.Concat(omit).Where(id => !all.Contains(id)).Distinct().OrderBy(id => id).ToArray();
            if (unknown.Length != 0) throw new ArgumentException("IDs not in the host model-element inventory: " + string.Join(", ", unknown));
            use.ExceptWith(omit);
            var ordered = use.OrderBy(id => id).ToArray();
            int middle = (ordered.Length + 1) / 2;
            if (half == 1) ordered = ordered.Take(middle).ToArray();
            else if (half == 2) ordered = ordered.Skip(middle).ToArray();
            else if (half != 0) throw new ArgumentException("Invalid split selection.");
            if (ordered.Length == 0) throw new ArgumentException("No candidate elements remain. Change the selection or split.");
            return ordered;
        }

        private static string Csv(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
        internal static void WriteInventory(string path, IEnumerable<DiagnosticElement> inventory)
        {
            using (var file = new StreamWriter(path, false, new UTF8Encoding(true)))
            {
                file.WriteLine("ElementId,UniqueId,Category,Family,Type,Workset,Class,ProjectCad");
                foreach (var e in inventory.OrderBy(e => e.Id))
                    file.WriteLine(e.Id.ToString(CultureInfo.InvariantCulture) + "," + string.Join(",", new[] {
                        e.UniqueId, e.Category, e.Family, e.Type, e.Workset, e.Class, e.IsCad ? "true" : "false" }.Select(Csv)));
            }
        }
    }
}
