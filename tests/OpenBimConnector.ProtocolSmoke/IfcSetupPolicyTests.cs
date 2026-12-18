using System;
using System.IO;
using Bcfier.OpenBim.Revit2024;

internal static class IfcSetupPolicyTests
{
    // Shape of Autodesk's public configuration properties, no Autodesk binaries here.
    public enum FileType { Ifc, IfcZip }
    public enum LinkMode { DontExport, ExportAsSeparate }
    public sealed class FakeSetup
    {
        public FileType IFCFileType { get; set; } = FileType.IfcZip;
        public LinkMode ExportLinkedFiles { get; set; } = LinkMode.ExportAsSeparate;
        public bool StoreIFCGUID { get; set; } = true;
        public bool Export2DElements { get; set; } = true;
        public bool VisibleElementsOfCurrentView { get; set; }
        public bool UseActiveViewGeometry { get; set; } = true;
        public long ActiveViewId { get; set; } = 999;
        public long ActivePhaseId { get; set; } = -1;
        public bool ExportRoomsInView { get; set; } = true;
        public string IFCVersion { get; set; } = "IFC2x3CV2";
        public double TessellationLevelOfDetail { get; set; } = 0.25;
        public string ExcludeFilter { get; set; } = "IfcBuildingElementProxy";
        public string SitePlacement { get; set; } = "Project";
        public bool ExportIFCCommonPropertySets { get; set; }
        public bool ExportBaseQuantities { get; set; } = true;
        public bool UseOnlyTriangulation { get; set; } = true;
        public FakeSetup Clone() => (FakeSetup)MemberwiseClone();
    }

    internal static void Run()
    {
        var original = new FakeSetup();
        var copy = (FakeSetup)IfcSetupPolicy.CopyForHost(original, true, 123L, -1L, 7L);
        Check(copy != original && original.IFCFileType == FileType.IfcZip && original.ExportLinkedFiles == LinkMode.ExportAsSeparate &&
            original.ActiveViewId == 999 && original.StoreIFCGUID && original.Export2DElements, "native setup clone leaves original unchanged");
        Check(copy.IFCFileType == FileType.Ifc && copy.ExportLinkedFiles == LinkMode.DontExport && !copy.StoreIFCGUID && !copy.Export2DElements,
            "native setup connector overrides file type, links, GUID writeback and 2D only");
        Check(copy.VisibleElementsOfCurrentView && copy.UseActiveViewGeometry && copy.ActiveViewId == 123 && copy.ActivePhaseId == 7 &&
            copy.ExportRoomsInView, "native setup uses chosen 3D view and phase instead of active sheet");
        Check(copy.IFCVersion == original.IFCVersion && copy.TessellationLevelOfDetail == 0.25 && copy.ExcludeFilter == original.ExcludeFilter &&
            copy.SitePlacement == original.SitePlacement && !copy.ExportIFCCommonPropertySets && copy.ExportBaseQuantities &&
            copy.UseOnlyTriangulation, "schema, tessellation, class exclusion, site, property sets and geometry flags preserved");
        var full = (FakeSetup)IfcSetupPolicy.CopyForHost(original, false, 123L, -1L, 8L);
        Check(!full.VisibleElementsOfCurrentView && !full.UseActiveViewGeometry && full.ActiveViewId == -1 && !full.ExportRoomsInView &&
            full.ActivePhaseId == 8, "full model never uses incidental active-view geometry");
        original.UseActiveViewGeometry = false;
        var view = (FakeSetup)IfcSetupPolicy.CopyForHost(original, true, 123L, -1L, 7L);
        Check(view.VisibleElementsOfCurrentView && !view.UseActiveViewGeometry && view.ActiveViewId == -1,
            "view visibility and use-view-geometry remain independent");
        Reject(() => IfcSetupPolicy.CopyForHost(new object(), true, 1L, -1L, 7L), "incompatible native UI contract fails closed");
        var phases = new long[] { 4, 7, 8 };
        Check(IfcSetupPolicy.ResolvePhase(true, 7, 4, phases) == 7, "view phase takes precedence");
        Check(IfcSetupPolicy.ResolvePhase(false, -1, 4, phases) == 4, "full model respects native setup phase");
        Check(IfcSetupPolicy.ResolvePhase(false, -1, -1, phases) == 8, "unspecified phase defaults to last phase");
        Reject(() => IfcSetupPolicy.ResolvePhase(false, -1, 9, phases), "stale native phase blocks export");
        Reject(() => IfcSetupPolicy.ResolvePhase(true, -1, 4, phases), "invalid view phase blocks export");
        var keys = new[] { "native:A", "native:B", IfcSetupPolicy.LegacyKey };
        Check(IfcSetupPolicy.SelectionIndex("native:B", keys) == 1, "remembered native configuration restored by exact key");
        Check(IfcSetupPolicy.SelectionIndex("native:missing", keys) == -1 && IfcSetupPolicy.SelectionIndex(null, keys) == -1,
            "missing or unselected setup never silently falls back");
        string a = IfcSetupPolicy.Fingerprint("native:A", "module", "json", "view", "7", "mapping");
        Check(a == IfcSetupPolicy.Fingerprint("native:A", "module", "json", "view", "7", "mapping") &&
            a != IfcSetupPolicy.Fingerprint("native:A", "module", "changed geometry", "view", "7", "mapping") &&
            a != IfcSetupPolicy.Fingerprint("native:A", "changed module", "json", "view", "7", "mapping") &&
            a != IfcSetupPolicy.Fingerprint("native:A", "module", "json", "view", "7", "changed mapping"),
            "setup fingerprint binds effective options, installed exporter and external inputs");
        var jsonA = IfcSetupPolicy.CanonicalJson("{\"z\":3,\"class\":{\"b\":true,\"a\":null},\"items\":[2,1]}");
        var jsonB = IfcSetupPolicy.CanonicalJson("{\"items\":[2,1],\"class\":{\"a\":null,\"b\":true},\"z\":3}");
        Check(jsonA == jsonB, "native setup JSON object member order has no effect on fingerprint");
        Check(jsonA != IfcSetupPolicy.CanonicalJson("{\"items\":[1,2],\"class\":{\"a\":null,\"b\":true},\"z\":3}"),
            "native setup JSON array order still affects fingerprint");
        Check(jsonA != IfcSetupPolicy.CanonicalJson("{\"items\":[2,1],\"class\":{\"a\":null,\"b\":false},\"z\":3}"),
            "native setup JSON value changes still affect fingerprint");
        IfcSetupPolicy.VerifyFileInputs(new string[0], new string[0]);
        Check(true, "frozen setup with no enabled external inputs validates");
        string temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(temp, "mapping A");
            string before = IfcSetupPolicy.FileInput(temp);
            IfcSetupPolicy.VerifyFileInputs(new[] { temp }, new[] { before });
            Check(true, "frozen setup validates unchanged external input");
            File.WriteAllText(temp, "mapping B");
            Reject(() => IfcSetupPolicy.VerifyFileInputs(new[] { temp }, new[] { before }), "frozen setup blocks changed external input");
            Check(before != IfcSetupPolicy.FileInput(temp), "enabled mapping file byte change invalidates setup identity");
            File.Delete(temp);
            Reject(() => IfcSetupPolicy.FileInput(temp), "missing enabled mapping file blocks setup");
            Reject(() => IfcSetupPolicy.VerifyFileInputs(new[] { temp }, new[] { before }), "frozen setup blocks deleted external input");
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void Reject(Action action, string label)
    {
        try { action(); } catch (Exception ex) when (ex is InvalidOperationException || ex is IOException)
        { Console.WriteLine("PASS: " + label); return; }
        throw new Exception("FAIL: " + label);
    }
    private static void Check(bool success, string label)
    { if (!success) throw new Exception("FAIL: " + label); Console.WriteLine("PASS: " + label); }
}
