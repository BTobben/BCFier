using System;
using System.IO;
using System.Linq;
using Bcfier.OpenBim.Revit2024;

internal static class ExportPolicyTests
{
    internal static void Run()
    {
        var single = ExportPolicy.IdOption(new long[] { 22249974 });
        Check(single.Key == "SingleElement" && single.Value == "22249974", "single direct IFC option");
        var multi = ExportPolicy.IdOption(new long[] { 5000000000L, 22249974, 22231198, 22249974 });
        Check(multi.Key == "ElementsForExport" && multi.Value == "22231198;22249974;5000000000", "multi IFC option semicolon separator, deterministic distinct 64-bit IDs");
        Reject(() => ExportPolicy.IdOption(new long[0]), "empty direct export fails closed");
        Reject(() => ExportPolicy.IdOption(new long[] { 1, -1 }), "invalid direct ID fails closed");
        var ids = new long[] { 10, 11, 12, 13 };
        Check(ExportPolicy.EligibleIds(ids, new long[] { 11, 13, 99 }, true).SequenceEqual(new long[] { 10, 12 }), "CAD exclusion restricted to chosen collector scope");
        Check(ExportPolicy.EligibleIds(ids, new long[] { 11, 13 }, false).SequenceEqual(ids), "CAD override retains scope IDs");
        Check(ExportPolicy.EligibleIds(new long[] { 11 }, new long[] { 11 }, true).Length == 0, "CAD-only subset becomes empty rather than whole model");
        var counts = ExportPolicy.Counts(new[] { new DiagnosticElement { Category = "Ducts" },
            new DiagnosticElement { Category = "Pipes" }, new DiagnosticElement { Category = "Ducts" } }, e => e.Category);
        Check(counts.Length == 2 && counts[0].Name == "Ducts" && counts[0].Count == 2 && counts[1].Count == 1, "candidate grouping counts");
        var validViews = new[] { "view1", "view2" };
        var saved = new ExportPreference { Scope = "Coordination view", ViewUniqueId = "view2", ExcludeCad = false, IfcSetupKey = "native:DKC" };
        Check(ExportPolicy.ScopeIndex(null, null, validViews) == -1, "sheet/no valid view never defaults to full model");
        Check(ExportPolicy.ScopeIndex(null, "view1", validViews) == 1, "eligible active view selected");
        Check(ExportPolicy.ScopeIndex(saved, "view1", validViews) == 2, "remembered view preferred over active view");
        Check(ExportPolicy.ScopeIndex(saved, "view1", new[] { "view1" }) == -1, "deleted remembered view requires explicit new choice");
        Check(ExportPolicy.ScopeIndex(new ExportPreference { Scope = "Full model" }, "view1", validViews) == 0, "explicit remembered full scope retained");
        string root = Path.Combine(Path.GetTempPath(), "bcfier-export-settings-" + Guid.NewGuid().ToString("N"));
        try
        {
            Check(!ExportPolicy.SavePreference(root, "project", "", saved), "unsaved projects never persist ambiguous settings");
            Check(new ExportPreference().ExcludeCad, "CAD exclusions default on");
            Check(ExportPolicy.SavePreference(root, "project", @"C:\Model.rvt", saved), "saved project settings written");
            var read = ExportPolicy.ReadPreference(root, "project", @"C:\Model.rvt");
            Check(read.ViewUniqueId == "view2" && !read.ExcludeCad && read.IfcSetupKey == "native:DKC", "view and CAD policy round trip");
            Check(ExportPolicy.ReadPreference(root, "other", @"C:\Model.rvt") == null &&
                ExportPolicy.ReadPreference(root, "project", @"C:\Other.rvt") == null, "project/path preferences isolated");
            ExportPolicy.SavePreference(root, "project", @"C:\Model.rvt", new ExportPreference { Scope = "Full model", ExcludeCad = true });
            Check(ExportPolicy.ReadPreference(root, "project", @"C:\Model.rvt").Scope == "Full model" &&
                ExportPolicy.ReadPreference(root, "project", @"C:\Model.rvt").ExcludeCad, "settings atomic replacement");
            File.WriteAllText(ExportPolicy.PreferencePath(root, "project", @"C:\Model.rvt"), "{invalid");
            Check(ExportPolicy.ReadPreference(root, "project", @"C:\Model.rvt") == null, "malformed settings ignored safely");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private static void Reject(Action action, string label)
    {
        try { action(); } catch (ArgumentException) { Console.WriteLine("PASS: " + label); return; }
        throw new Exception("FAIL: " + label);
    }
    private static void Check(bool success, string label)
    { if (!success) throw new Exception("FAIL: " + label); Console.WriteLine("PASS: " + label); }
}
