using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bcfier.OpenBim.Revit2024;

internal static class SourcePreflightTests
{
    internal static void Run()
    {
        string dir = Path.Combine(Path.GetTempPath(), "bcfier-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string host = Path.Combine(dir, "host.rvt");
            string src = Path.Combine(dir, "bouwkundig-één.ifc");
            string cache = src + ".RVT";
            WriteIfc(src, 1);
            File.WriteAllText(cache, "synthetic cache");
            DateTime stamp = DateTime.UtcNow.AddMinutes(-5);
            File.SetLastWriteTimeUtc(src, stamp);
            File.SetLastWriteTimeUtc(cache, stamp.AddMinutes(1));

            var link = Link(cache);
            IfcLinkSources.Resolve(host, link);
            Check(link.Kind == "ifc" && link.SourcePath == src && link.ConfirmedSourceControls == 4 &&
                link.SourceResolution.StartsWith("Cache sibling") && link.Sha256 == IfcLinkSources.Digest(src),
                "cache sibling reused with complete GUID sample and digest");
            var relative = Link(Path.GetFileName(cache));
            IfcLinkSources.Resolve(host, relative);
            Check(relative.SourcePath == src && relative.SourceScanMemoized,
                "relative cache resolved against saved host directory and repeated preliminary scan reused");
            var direct = Link(cache, src);
            IfcLinkSources.Resolve(host, direct);
            Check(direct.SourcePath == src && direct.SourceResolution.StartsWith("Explicit IFC"), "explicit IFC preferred");
            var preflight = new CoordinationPackage { Links = new List<LinkRecord> { direct } };
            Check(preflight.HostIfcPath == null && preflight.TransferBlockers().Length == 0,
                "preflight succeeds without an exported host");

            File.SetLastWriteTimeUtc(src, stamp.AddMinutes(2));
            var stale = Link(cache);
            IfcLinkSources.Resolve(host, stale);
            Check(stale.Kind == "unresolved" && stale.SourceResolution.Contains("newer") &&
                stale.SourceCandidateNeedsReview, "newer source blocked before host export");
            File.SetLastWriteTimeUtc(src, stamp);

            string wrong = Path.Combine(dir, "wrong.ifc");
            WriteIfc(wrong, 9);
            File.SetLastWriteTimeUtc(wrong, stamp); // isolate GUID mismatch from the timestamp guard
            Check(!IfcLinkSources.Assign(host, stale, wrong, "Manual", true) &&
                stale.SourceResolution.Contains("GUID sample"), "manual incorrect IFC rejected");
            Check(IfcLinkSources.Assign(host, stale, src, "Manual", true), "manual correct source accepted");

            string partialPath = Path.Combine(dir, "partial.ifc");
            string partialCache = partialPath + ".RVT";
            File.WriteAllText(partialCache, "synthetic cache");
            File.SetLastWriteTimeUtc(partialCache, stamp.AddMinutes(1));
            WriteIfc(partialPath, 1, 12);
            File.SetLastWriteTimeUtc(partialPath, stamp);
            var partial = SampledLink(partialCache, 14);
            IfcLinkSources.Resolve(host, partial);
            Check(partial.Kind == "ifc" && partial.ConfirmedSourceControls == 12 && partial.SourceSampleCount == 14 &&
                partial.MissingSourceControlGuids.SequenceEqual(new[] { (13).ToString("D22"), (14).ToString("D22") }) &&
                partial.Controls.Count == 14, "12/14 cache source accepted; absent identities diagnosed, original sample preserved");
            WriteIfc(partialPath, 1, 11);
            File.SetLastWriteTimeUtc(partialPath, stamp);
            var meirlo = SampledLink(partialCache, 14);
            IfcLinkSources.Resolve(host, meirlo);
            Check(meirlo.Kind == "ifc" && meirlo.ConfirmedSourceControls == 11 &&
                meirlo.MissingSourceControlGuids.Length == 3,
                "11/14 Dorpsplein cache source accepted with spread and missing GUID diagnostics");
            var explicitMierlo = SampledLink(partialPath, 14);
            IfcLinkSources.Resolve(host, explicitMierlo);
            Check(explicitMierlo.Kind == "ifc" && explicitMierlo.ConfirmedSourceControls == 11,
                "11/14 explicit IFC path accepted");
            WriteIfc(partialPath, 1, 9);
            File.SetLastWriteTimeUtc(partialPath, stamp);
            var below = SampledLink(partialCache, 14);
            IfcLinkSources.Resolve(host, below);
            Check(below.Kind == "unresolved" && below.SourceResolution.Contains("9/14"),
                "9/14 cache source rejected as below two-thirds");
            WriteIfc(partialPath, 1, 12);
            File.SetLastWriteTimeUtc(partialPath, stamp);
            var collinear = SampledLink(partialCache, 14);
            foreach (var c in collinear.Controls.Take(12))
                c.HostCenterMetres = new[] { (double)collinear.Controls.IndexOf(c), 0d, 0d };
            IfcLinkSources.Resolve(host, collinear);
            Check(collinear.Kind == "unresolved" && collinear.SourceResolution.Contains("collinear"),
                "high source match with collinear confirmed points still rejected");

            string second = Path.Combine(dir, "duplicate.ifc");
            WriteIfc(second, 1);
            var ambiguous = Link(src, second);
            IfcLinkSources.Resolve(host, ambiguous);
            Check(ambiguous.Kind == "unresolved" && ambiguous.SourceResolution.Contains("Multiple") &&
                ambiguous.SourceCandidateNeedsReview, "multiple explicit IFCs require manual resolution");
            var absent = Link(Path.Combine(dir, "missing.ifc.RVT"));
            IfcLinkSources.Resolve(host, absent);
            Check(absent.Kind == "unresolved" && absent.SourcePath == null, "missing IFC cache sibling does not guess");
            var native = Link(Path.Combine(dir, "native.rvt"));
            IfcLinkSources.Resolve(host, native);
            Check(native.Kind == "native-rvt", "native RVT distinguished from generated cache");
            Check(new CoordinationPackage { Links = new List<LinkRecord> { native } }.TransferBlockers().Length == 1,
                "native RVT cannot silently disappear from federation");
            Check(IfcLinkSources.Assign(host, native, src, "Separate RVT IFC", true) && native.OriginalKind == "native-rvt",
                "separately exported native RVT IFC accepted after identity checks");

            var duplicate = new CoordinationPackage { Links = new List<LinkRecord> { direct, native } };
            Check(duplicate.TransferBlockers().Any(b => b.Contains("duplicate basename")), "duplicate instance blocked before export");

            var changed = new CoordinationPackage { Links = new List<LinkRecord> { direct } };
            // Same size and timestamp but different bytes: hash, not just file metadata, must detect it.
            string data = File.ReadAllText(src);
            File.WriteAllText(src, data.Replace("IFCWALL", "IFCSLAB"));
            File.SetLastWriteTimeUtc(src, stamp);
            bool hashRejected = false;
            try { changed.VerifyLinkSources(true); }
            catch (IOException ex) { hashRejected = ex.Message.Contains("content changed"); }
            Check(hashRejected, "preflight digest detects same-size timestamp-preserved content change");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static LinkRecord Link(params string[] hints)
    {
        var points = new[] { new[] { 0d, 0, 0 }, new[] { 3d, 0, 1 }, new[] { 0d, 4, 2 }, new[] { 3d, 4, 3 } };
        return new LinkRecord
        {
            Loaded = true, InstanceName = Path.GetFileName(hints[0]), PathHints = hints,
            Controls = points.Select((p, i) => new ControlElement { Guid = (i+1).ToString("D22"), HostCenterMetres = p }).ToList()
        };
    }

    private static LinkRecord SampledLink(string path, int count)
    {
        var result = Link(path);
        result.Controls = Enumerable.Range(1, count).Select(i => new ControlElement
        {
            Guid = i.ToString("D22"),
            HostCenterMetres = new[] { (double)(i % 5) * 2, (double)(i / 5) * 3, 0d }
        }).ToList();
        return result;
    }

    private static void WriteIfc(string file, int first, int count = 4) =>
        File.WriteAllLines(file, Enumerable.Range(first, count).Select(n => "#" + n + "=IFCWALL('" + n.ToString("D22") + "',$,$,$,$,$,$,$);"));

    private static void Check(bool success, string name)
    {
        if (!success) throw new Exception("FAIL: " + name);
        Console.WriteLine("PASS: " + name);
    }
}
