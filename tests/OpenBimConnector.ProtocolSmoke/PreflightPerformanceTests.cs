using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Bcfier.OpenBim.Revit2024;

internal static class PreflightPerformanceTests
{
    internal static void Run()
    {
        var physical = Enumerable.Range(1, 14).Select(i => new ControlElement
        {
            Guid = i.ToString("D22"),
            HostCenterMetres = new[] { (double)(i % 5) * 2, (double)(i / 5) * 3, 0d }
        }).ToList();
        var datum = Enumerable.Range(20, 5).Select(i => new ControlElement { Guid = i.ToString("D22"),
            DatumLike = true, HostCenterMetres = new[] { (double)i * 1000, (double)(i % 2) * 1000, 0d } }).ToList();
        var sample = ControlSampler.Select(physical.Concat(datum));
        Check(sample.Count == 14 && sample.All(c => !c.DatumLike),
            "physical controls preferred over extreme Revit datums");
        Check(ControlSampler.Select(datum).Count == 5 && ControlSampler.Select(datum).All(c => c.DatumLike),
            "datum-only grids model still receives controls");
        var repeated = ControlSampler.Select(physical.Concat(new[] { physical[0] }));
        Check(repeated.Count == 13 && !repeated.Any(c => c.Guid == physical[0].Guid), "duplicate GUIDs excluded");
        Check(sample.Select(c => c.Guid).SequenceEqual(ControlSampler.Select(physical.Concat(datum).Reverse()).Select(c => c.Guid)),
            "farthest-point sampler deterministic independent of enumeration order");

        string dir = Path.Combine(Path.GetTempPath(), "bcfier-stream-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "source.ifc");
            string guid = (3).ToString("D22");
            string other = (4).ToString("D22");
            string source = new string(' ', 262138) + "#42=IFCWALL('" + guid + "',#1,$,$,$,$,$,$);" +
                new string(' ', 500000) + "#43=IFCSLAB('" + other + "',#1,$,$,$,$,$,$);";
            File.WriteAllText(file, source);
            DateTime stamp = DateTime.UtcNow.AddMinutes(-1);
            File.SetLastWriteTimeUtc(file, stamp);
            var scan = IfcSourceControls.Inspect(file, new[] { guid, other }, true);
            Check(scan.Confirmed.SetEquals(new[] { guid, other }) && scan.Sha256 == IfcLinkSources.Digest(file) && !scan.FromMemo,
                "single-pass IFC scan and hash include buffer boundaries and entire source");
            var memo = IfcSourceControls.Inspect(file, new[] { other, guid }, true);
            Check(memo.FromMemo && memo.Sha256 == scan.Sha256, "identical candidate set uses bounded in-session preliminary memo");
            File.WriteAllText(file, source.Replace("IFCSLAB", "IFCBEAM"));
            File.SetLastWriteTimeUtc(file, stamp);
            var fresh = IfcSourceControls.Inspect(file, new[] { guid, other }, false);
            Check(!fresh.FromMemo && fresh.Sha256 != scan.Sha256 && fresh.Confirmed.SetEquals(scan.Confirmed),
                "mandatory fresh transfer scan detects same-size timestamp-preserved byte change");
            string zip = Path.Combine(dir, "source.ifczip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(z.CreateEntry("source.ifc").Open())) writer.Write(source);
            var zipped = IfcSourceControls.Inspect(zip, new[] { guid, other });
            Check(zipped.Confirmed.SetEquals(new[] { guid, other }) && zipped.Sha256 == IfcLinkSources.Digest(zip),
                "IFCZIP scan hashes compressed file, not decompressed bytes");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void Check(bool success, string label)
    {
        if (!success) throw new Exception("FAIL: " + label);
        Console.WriteLine("PASS: " + label);
    }
}
