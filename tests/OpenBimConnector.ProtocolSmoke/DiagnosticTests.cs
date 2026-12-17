using System;
using System.IO;
using System.Linq;
using Bcfier.OpenBim.Revit2024;

internal static class DiagnosticTests
{
    internal static void Run()
    {
        var ids = new long[] { 22249974, 22231198, 1, 7, 9, 5000000000L };
        var inventory = ids.Select(id => new DiagnosticElement { Id = id, Category = "Generic Models", Family = "Profile, \"A\"", Type = "Large", Workset = "W52", Class = "FamilyInstance", UniqueId = "id-" + id }).ToArray();
        Check(DiagnosticPlan.ParseIds("22231198; 22249974,\n5000000000 22231198").SequenceEqual(new long[] { 22231198, 22249974, 5000000000L }), "diagnostic ID parser preserves long IDs, sorts and deduplicates");
        Reject(() => DiagnosticPlan.ParseIds("1,invalid"), "diagnostic invalid ID rejected");
        Reject(() => DiagnosticPlan.ParseIds("-1"), "diagnostic nonpositive ID rejected");
        Check(DiagnosticPlan.Select(inventory, null, new long[] { 22249974, 22231198 }, 0).SequenceEqual(new long[] { 1, 7, 9, 5000000000L }), "diagnostic full inventory minus exclusions");
        Check(DiagnosticPlan.Select(inventory, new long[] { 22231198, 22249974 }, null, 0).SequenceEqual(new long[] { 22231198, 22249974 }), "diagnostic exact inclusion");
        var first = DiagnosticPlan.Select(inventory, null, new long[] { 7 }, 1);
        var second = DiagnosticPlan.Select(inventory.Reverse(), null, new long[] { 7 }, 2);
        Check(first.Length == 3 && second.Length == 2 && !first.Intersect(second).Any() &&
            first.Concat(second).SequenceEqual(DiagnosticPlan.Select(inventory, null, new long[] { 7 }, 0)), "diagnostic halves deterministic, disjoint and complete including odd sizes");
        Reject(() => DiagnosticPlan.Select(inventory, null, new long[] { 12345 }, 0), "diagnostic unknown exclusion rejected");
        Reject(() => DiagnosticPlan.Select(inventory, new long[] { 12345 }, null, 0), "diagnostic unknown inclusion rejected");
        Reject(() => DiagnosticPlan.Select(inventory, new long[] { 1 }, null, 2), "diagnostic empty half rejected");
        Reject(() => DiagnosticPlan.Select(inventory, new long[] { 1 }, new long[] { 1 }, 0), "diagnostic empty result rejected");
        string folder = Path.Combine(Path.GetTempPath(), "bcfier-diagnostics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string csv = Path.Combine(folder, "inventory.csv");
            DiagnosticPlan.WriteInventory(csv, inventory);
            Check(File.ReadAllLines(csv).Length == 7 && File.ReadAllText(csv).Contains("\"Profile, \"\"A\"\"\""), "diagnostic CSV quotes commas and quotes");
            var cache = new HostIfcReuse();
            string source = Path.Combine(folder, "host.ifc"), target = Path.Combine(folder, "copy.ifc");
            File.WriteAllText(source, "ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\nENDSEC;\n");
            Check(!cache.Register("key", source), "incomplete host IFC not cached");
            File.AppendAllText(source, "END-ISO-10303-21;\n");
            Check(!cache.Register(null, source) && cache.Register("key", source), "host cache requires known fingerprint and complete STEP envelope");
            string digest;
            Check(!cache.TryCopy("other", target, out digest) && !File.Exists(target), "host cache does not copy mismatched fingerprint");
            Check(cache.TryCopy("key", target, out digest) && digest == IfcLinkSources.Digest(target) && digest == IfcLinkSources.Digest(source), "host cache copies identical verified bytes");
            File.Delete(target);
            File.AppendAllText(source, "tampered");
            Check(!cache.TryCopy("key", target, out digest) && !File.Exists(target), "tampered host cache rejected");
            File.WriteAllText(source, "ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\nENDSEC;\nEND-ISO-10303-21;\n");
            Check(cache.Register("key", source), "host cache can register fresh export");
            cache.Clear();
            Check(!cache.TryCopy("key", target, out digest) && !File.Exists(target), "host cache invalidation prevents reuse");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void Reject(Action action, string label)
    {
        try { action(); } catch (ArgumentException) { Console.WriteLine("PASS: " + label); return; }
        throw new Exception("FAIL: " + label);
    }
    private static void Check(bool success, string label)
    { if (!success) throw new Exception("FAIL: " + label); Console.WriteLine("PASS: " + label); }
}
