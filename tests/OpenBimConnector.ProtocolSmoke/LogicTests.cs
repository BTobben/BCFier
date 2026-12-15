using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using Bcfier.OpenBim.Revit2024;

internal static class LogicTests
{
    private const string Id = "3t3TDZl_D9NOIWB2vfkCN6";
    private const string Other = "0ABCDEF0123456789abcde";
    internal static void Run()
    {
        Assert(IfcIdentity.Compress(Guid.Parse("f70dd363-bfe3-495d-84a0-2c2e69b8c5c6")) == Id, "IFC compressed UUID");
        Assert(IfcIdentity.Valid(Id) && !IfcIdentity.Valid("4" + Id.Substring(1)), "IFC GUID validity");
        var points = new[] { new[] { 0d, 0, 0 }, new[] { 3d, 0, 1 }, new[] { 0d, 4, 2 }, new[] { 3d, 4, 3 } };
        var pairs = points.Select(p => new PointPair { From = p, To = new[] { -p[1] + 100, p[0] - 25, p[2] + 6 } }).ToList();
        var fit = RigidPlacement.Fit(pairs);
        Assert(Math.Abs(fit.Angle - Math.PI / 2) < 1e-10 && fit.MaxError < 1e-9, "rotation and translation");
        Assert(RigidPlacement.Distance(fit.Map(new[] { 2d, 3, 4 }), new[] { 97d, -23, 10 }) < 1e-9, "out-of-sample transform");
        pairs[0].To[2] += 0.1;
        Reject(() => RigidPlacement.Fit(pairs), "inconsistent geometry");
        Reject(() => RigidPlacement.Fit(points.Select(p => new PointPair { From = p, To = new[] { -p[0], p[1], p[2] } }).ToList()), "reflection");
        Reject(() => RigidPlacement.Fit(Enumerable.Range(0, 5).Select(i => new PointPair { From = new[] { (double)i, 0, 0 }, To = new[] { (double)i, 0, 0 } }).ToList()), "collinear");
        string folder = Path.Combine(Path.GetTempPath(), "bcfier-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string bcf = Path.Combine(folder, "issues.bcfzip");
            using (var z = ZipFile.Open(bcf, ZipArchiveMode.Create))
            {
                Write(z, "topic/markup.bcf", "<Markup><Topic Guid='topic' TopicStatus='Open'><Title>Clash</Title></Topic></Markup>");
                Write(z, "topic/a.bcfv", "<VisualizationInfo><Components><Selection><Component IfcGuid='" + Id + "'/><Component IfcGuid='" + Id + "'/></Selection></Components></VisualizationInfo>");
                Write(z, "topic/b.bcfv", "<VisualizationInfo><Components><Visibility DefaultVisibility='false'><Exceptions><Component IfcGuid='" + Other + "'/></Exceptions></Visibility></Components></VisualizationInfo>");
                Write(z, "topic/c.bcfv", "<VisualizationInfo><Components><Visibility DefaultVisibility='true'><Exceptions><Component IfcGuid='" + Id + "'/></Exceptions></Visibility></Components></VisualizationInfo>");
            }
            var topic = BcfArchive.Read(bcf).Single();
            Assert(topic.Views[0].Guids.SequenceEqual(new[] { Id }) && !topic.Views[0].FromVisibility, "BCF selection and deduplication");
            Assert(topic.Views[1].Guids.SequenceEqual(new[] { Other }) && topic.Views[1].FromVisibility, "BCF explicit visible exceptions");
            Assert(topic.Views[2].Guids.Length == 0, "BCF hidden objects are not issue objects");
            string bad = Path.Combine(folder, "bad.bcfzip");
            using (var z = ZipFile.Open(bad, ZipArchiveMode.Create))
                Write(z, "topic/markup.bcf", "<!DOCTYPE Markup [<!ENTITY x SYSTEM 'file:///secret'>]><Markup>&x;</Markup>");
            bool blocked = false;
            try { BcfArchive.Read(bad); } catch (XmlException) { blocked = true; }
            Assert(blocked, "BCF DTD prohibited");
            string ifc = Path.Combine(folder, "test.ifc");
            string source = new string(' ', 65530) + "#42=IFCWALL('" + Id + "',#1,$,$,$,$,$,$);";
            File.WriteAllText(ifc, source);
            Assert(IfcSourceControls.Confirm(ifc, new[] { Id, Other }).SetEquals(new[] { Id }), "IFC source identity across read boundary");
            string ifczip = Path.Combine(folder, "test.ifczip");
            using (var z = ZipFile.Open(ifczip, ZipArchiveMode.Create)) Write(z, "test.ifc", source);
            Assert(IfcSourceControls.Confirm(ifczip, new[] { Id, Other }).SetEquals(new[] { Id }), "IFCZIP source identity");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void Write(ZipArchive z, string name, string content)
    {
        using (var writer = new StreamWriter(z.CreateEntry(name).Open())) writer.Write(content);
    }
    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL: " + name);
        Console.WriteLine("PASS: " + name);
    }
    private static void Reject(Action a, string name)
    {
        try { a(); } catch (InvalidOperationException) { Assert(true, name); return; }
        throw new Exception("FAIL: " + name + " was accepted.");
    }
}
