using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using Bcfier.OpenBim.Revit2024;

internal static class NativeCacheTests
{
    internal static void Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "bcfier-native-cache-" + Guid.NewGuid().ToString("N"));
        string packages = Path.Combine(root, "Packages", "test");
        Directory.CreateDirectory(packages);
        try
        {
            string key = NativeIfcCache.Key("session1", "native-model", "revision1", "worksets1", "profile1");
            Check(key != NativeIfcCache.Key("session1", "native-model", "revision2", "worksets1", "profile1")
                && key != NativeIfcCache.Key("session2", "native-model", "revision1", "worksets1", "profile1")
                && key != NativeIfcCache.Key("session1", "native-model", "revision1", "worksets2", "profile1"),
                "native cache invalidated by revision, session or loaded workset state");
            Check(NativeIfcCache.Key("ab", "c") != NativeIfcCache.Key("a", "bc"), "cache key boundaries unambiguous");
            string file = Path.Combine(packages, "native-example.ifc");
            File.WriteAllLines(file, Enumerable.Range(1, 4)
                .Select(i => "#" + i + "=IFCWALL('" + i.ToString("D22") + "',$,$,$,$,$,$,$);"));
            NativeIfcCache.Save(root, key, file, IfcLinkSources.Digest(file));
            Check(NativeIfcCache.Read(root, key)?.Path == file && NativeIfcCache.Read(root, null) == null,
                "verified native IFC cache reused only with exact valid key");
            File.AppendAllText(file, "\n/* changed bytes */");
            Check(NativeIfcCache.Read(root, key) == null, "tampered native IFC cache not reused");
            NativeIfcCache.Save(root, key, file, IfcLinkSources.Digest(file));
            Check(NativeIfcCache.Read(root, key)?.Sha256 == IfcLinkSources.Digest(file),
                "newly verified cache may update its index");

            var controls = Enumerable.Range(1, 14).Select(i => new ControlElement {
                Guid = i.ToString("D22"), HostCenterMetres = new[] { (double)(i % 3) * 3, (double)(i / 3) * 4, 0d }
            }).ToList();
            var link = new LinkRecord { InstanceName = "native.rvt", Loaded = true, OriginalKind = "native-rvt",
                Kind = "native-rvt-export", NativeModelIdentity = "unique-model", Controls = controls };
            var plan = new CoordinationPackage { Links = new List<LinkRecord> { link } };
            Check(plan.TransferBlockers(true).Length == 0 && plan.TransferBlockers().Length == 1,
                "planned native export permitted before export only");
            var duplicate = new LinkRecord { InstanceName = "other instance", Loaded = true, OriginalKind = "native-rvt",
                Kind = "native-rvt-export", NativeModelIdentity = "unique-model" };
            plan.Links.Add(duplicate);
            Check(plan.TransferBlockers(true).Any(x => x.Contains("Repeated native RVT")),
                "repeat native placement blocked before export");
            plan.Links.Remove(duplicate);
            Check(!IfcLinkSources.Assign(null, link, file, "manual", true), "manual native source still requires high GUID coverage");
            Check(IfcLinkSources.Assign(null, link, file, "generated native export", false, true) &&
                link.ConfirmedSourceControls == 4 && plan.TransferBlockers().Length == 0,
                "proven native-generated export can use four confirmed spatially distributed GUIDs");
            var originalIfc = new LinkRecord { Loaded = true, OriginalKind = "linked-ifc", Kind = "unresolved", Controls = controls };
            Check(!IfcLinkSources.Assign(null, originalIfc, file, "not native", false, true),
                "native export allowance does not weaken original IFC source guard");
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL: " + label);
        Console.WriteLine("PASS: " + label);
    }
}
