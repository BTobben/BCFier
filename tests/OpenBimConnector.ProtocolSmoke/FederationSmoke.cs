using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bcfier.OpenBim.Revit2024;

// Same data-only DTOs and orchestration as the add-in; no Autodesk references.
namespace Bcfier.OpenBim.Revit2024
{
    internal static class LocalSettings { internal static string Root => Environment.GetEnvironmentVariable("BCFIER_FAKE_ROOT"); }
}
internal static class FederationSmoke
{
    private static readonly double[][] Points = { new[] { 0d, 0, 0 }, new[] { 3d, 0, 1 },
        new[] { 0d, 4, 2 }, new[] { 3d, 4, 3 } };
    internal static void Run(string exe)
    {
        string root = Path.Combine(Path.GetTempPath(), "bcfier-federation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("BCFIER_FAKE_ROOT", root);
        try
        {
            Environment.SetEnvironmentVariable("BCFIER_FAKE_MODE", "federation");
            string arch = Path.Combine(root, "arch.ifc"), structure = Path.Combine(root, "struct.ifc");
            WriteIfc(arch, 5); WriteIfc(structure, 9);
            var first = Package(root, "first", arch, structure);
            // Simulate a generated cache identity absent from the source with four real controls.
            first.Links[0].Controls.Add(new ControlElement { Guid = (99).ToString("D22"),
                HostCenterMetres = new[] { 9000d, 500d, 200d } });
            first.Links[0].SourceSampleCount = 5;
            first.Links[0].ConfirmedSourceControls = 4;
            first.Links[0].MissingSourceControlGuids = new[] { (99).ToString("D22") };
            string result = FederationTransfer.Run(exe, first, false);
            Check(first.Links[0].Controls.Count == 4 && first.Links[0].Controls.All(c => c.Guid != (99).ToString("D22")),
                "only accepted source GUIDs reach federation placement");
            var mismatched = Package(root, "mismatched", arch, structure);
            mismatched.Links[0].SourceSampleCount = 4;
            mismatched.Links[0].ConfirmedSourceControls = 4;
            mismatched.Links[0].MissingSourceControlGuids = new[] { (5).ToString("D22") };
            bool wrongSet = false;
            try { FederationTransfer.Run(exe, mismatched, false); }
            catch (InvalidOperationException ex) { wrongSet = ex.Message.Contains("GUID set changed since preflight"); }
            Check(wrongSet, "preflight accepted GUID set must survive source recheck before viewer mutation");
            Check(result.Contains("Placement applied: arch.ifc") && result.Contains("Placement applied: struct.ifc")
                && result.Contains("Post-check arch.ifc") && result.Contains("Post-check struct.ifc"), "full federation alignment");
            File.AppendAllText(arch, "\n/* changed revision */\n");
            var second = Package(root, "second", arch, structure);
            result = FederationTransfer.Run(exe, second, true);
            Check(result.Contains("Host replaced.") && result.Contains("IFC replaced: arch.ifc")
                && result.Contains("IFC retained: struct.ifc") && result.Contains("Post-check struct.ifc"), "incremental replacement and reread");
            Check(FederationTransfer.Previous(second).HostIfcPath == second.HostIfcPath, "successful session pointer");
            second.ExportScope = "Coordination view";
            second.ExportViewUniqueId = "different-view";
            bool wrongScope = false;
            try { FederationTransfer.Previous(second); }
            catch (InvalidOperationException ex) { wrongScope = ex.Message.Contains("scope/view/phase or CAD policy changed"); }
            Check(wrongScope, "changed export view requires new preview before export");
            var changedCad = Package(root, "cad-policy", arch, structure);
            changedCad.ExcludeCad = !second.ExcludeCad;
            bool wrongCad = false;
            try { FederationTransfer.Previous(changedCad); }
            catch (InvalidOperationException ex) { wrongCad = ex.Message.Contains("CAD policy changed"); }
            Check(wrongCad, "changed CAD policy requires new preview before export");
            var changedSetup = Package(root, "ifc-setup", arch, structure);
            changedSetup.HostIfcSetupFingerprint = "different-options";
            bool wrongSetup = false;
            try { FederationTransfer.Previous(changedSetup); }
            catch (InvalidOperationException ex) { wrongSetup = ex.Message.Contains("IFC setup"); }
            Check(wrongSetup, "changed native setup fingerprint requires new preview before export");
            Environment.SetEnvironmentVariable("BCFIER_FAKE_MODE", "federation-bad-align");
            var third = Package(root, "third", arch, structure);
            bool rejected = false;
            try { FederationTransfer.Run(exe, third, false); }
            catch (InvalidOperationException ex) { rejected = ex.Message.Contains("failed independent reread"); }
            Check(rejected, "ignored Suite transform fails independent post-check");
            Check(FederationTransfer.Previous(third).HostIfcPath == second.HostIfcPath, "failed session not promoted");
        }
        finally
        {
            Environment.SetEnvironmentVariable("BCFIER_FAKE_ROOT", null);
            Directory.Delete(root, true);
        }
    }

    private static CoordinationPackage Package(string root, string run, string arch, string structure)
    {
        string folder = Path.Combine(root, run); Directory.CreateDirectory(folder);
        string host = Path.Combine(folder, "host-" + run + ".ifc"); WriteIfc(host, 1);
        return new CoordinationPackage {
            Schema = "test/2", HostIfcSetupKey = "native:Test", HostIfcSetupFingerprint = "original-options", HostIdentity = "host-project", HostDocumentPath = Path.Combine(root, "test.rvt"),
            DirectoryPath = folder, HostIfcPath = host, HostControls = Controls(1, p => p),
            Links = new List<LinkRecord> {
                Link(arch, 5, p => new[] { -p[1] + 20, p[0] + 4, p[2] + 1 }),
                Link(structure, 9, p => new[] { p[0] - 6, p[1] + 12, p[2] + 2 })
            }
        };
    }

    private static LinkRecord Link(string path, int first, Func<double[], double[]> map)
    {
        var info = new FileInfo(path);
        return new LinkRecord { InstanceUniqueId = Path.GetFileName(path), Loaded = true, Kind = "ifc", SourcePath = path,
            SourceBytes = info.Length, SourceLastWriteUtc = info.LastWriteTimeUtc.ToString("o"), Controls = Controls(first, map) };
    }
    private static List<ControlElement> Controls(int first, Func<double[], double[]> map) =>
        Points.Select((p, i) => new ControlElement { Guid = (first+i).ToString("D22"),
            HostCenterMetres = map(p) }).ToList();
    private static void WriteIfc(string path, int first) =>
        File.WriteAllLines(path, Enumerable.Range(first, 4).Select(n => "#" + n + "=IFCWALL('" + n.ToString("D22") + "',$,$,$,$,$,$,$);"));
    private static void Check(bool success, string name)
    {
        if (!success) throw new Exception("FAIL: " + name);
        Console.WriteLine("PASS: " + name);
    }
}
