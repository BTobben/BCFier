using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Bcfier.OpenBim.Revit2024
{
    internal static class FederationTransfer
    {
        private static string Digest(string path)
        {
            return IfcLinkSources.Digest(path);
        }

        private static string LastPath(CoordinationPackage package)
        {
            using (var sha = SHA256.Create())
            {
                string key = package.HostIdentity + "|" + package.HostDocumentPath;
                return Path.Combine(LocalSettings.Root, "Last-" +
                    BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(key))).Replace("-", "") + ".json");
            }
        }

        internal static CoordinationPackage Previous(CoordinationPackage package, bool checkScope = true, bool allowPlannedNative = false)
        {
            if (string.IsNullOrWhiteSpace(package.HostDocumentPath))
                throw new InvalidOperationException("Save the project before incremental updates.");
            var file = LastPath(package);
            if (!File.Exists(file)) throw new InvalidOperationException("No successful aligned session for this project. Send preview first.");
            var previous = Json.Create().Deserialize<CoordinationPackage>(File.ReadAllText(file));
            if (previous.Schema != package.Schema || previous.HostIdentity != package.HostIdentity ||
                !string.Equals(previous.HostDocumentPath, package.HostDocumentPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Previous federation identity/profile does not match the current project or connector version. Send preview first.");
            if (checkScope && (!string.Equals(previous.ExportScope, package.ExportScope, StringComparison.Ordinal) ||
                previous.ExportViewUniqueId != package.ExportViewUniqueId ||
                previous.HostActiveViewPhaseId != package.HostActiveViewPhaseId || previous.ExcludeCad != package.ExcludeCad ||
                previous.HostIfcSetupKey != package.HostIfcSetupKey || previous.HostIfcSetupFingerprint != package.HostIfcSetupFingerprint))
                throw new InvalidOperationException("Host IFC setup, export scope/view/phase or CAD policy changed. Send a new full preview.");
            var a = Active(previous).Select(x => x.InstanceUniqueId).OrderBy(x => x).ToArray();
            var b = package.Links.Where(x => x.Loaded && !x.Nested &&
                (x.Kind == "ifc" || (allowPlannedNative && x.Kind == "native-rvt-export"))).Select(x => x.InstanceUniqueId).OrderBy(x => x).ToArray();
            if (!a.SequenceEqual(b)) throw new InvalidOperationException("The loaded IFC instances changed. Send a new full preview.");
            // A rename that collides with another current filename would make sequential replace ambiguous.
            foreach (var link in Active(package))
                if (Active(previous).Any(old => old.InstanceUniqueId != link.InstanceUniqueId &&
                    string.Equals(Path.GetFileName(old.SourcePath), Path.GetFileName(link.SourcePath), StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Changed IFC filenames collide with another open model. Send a full preview.");
            return previous;
        }

        private static IEnumerable<LinkRecord> Active(CoordinationPackage p)
        {
            return p.Links.Where(l => l.Loaded && !l.Nested && l.Kind == "ifc");
        }

        internal static string Run(string executable, CoordinationPackage package, bool update)
        {
            package.VerifySources();
            var report = new List<string>();
            // Fresh scan + hash from one stream per plain IFC. Never trust the preflight memo here.
            var hostScan = IfcSourceControls.Inspect(package.HostIfcPath,
                (package.HostControls ?? new List<ControlElement>()).Select(c => c.Guid));
            if (!string.IsNullOrEmpty(package.HostSha256) && package.HostSha256 != hostScan.Sha256)
                throw new IOException("Host IFC changed after verified cache copy; viewer was not changed.");
            package.HostSha256 = hostScan.Sha256;
            package.HostControls = Confirm(package.HostIfcPath, package.HostControls, hostScan.Confirmed, report);
            foreach (var link in Active(package))
            {
                var scan = IfcSourceControls.Inspect(link.SourcePath,
                    (link.Controls ?? new List<ControlElement>()).Select(c => c.Guid));
                if (!string.IsNullOrEmpty(link.Sha256) && link.Sha256 != scan.Sha256)
                    throw new IOException("IFC content changed after preflight: " + Path.GetFileName(link.SourcePath));
                link.Sha256 = scan.Sha256;
                var matched = Confirm(link.SourcePath, link.Controls, scan.Confirmed, report);
                if (link.SourceSampleCount > 0)
                {
                    var expected = new HashSet<string>(link.Controls.Select(c => c.Guid), StringComparer.Ordinal);
                    expected.ExceptWith(link.MissingSourceControlGuids ?? new string[0]);
                    if (matched.Count != link.ConfirmedSourceControls ||
                        !expected.SetEquals(matched.Select(c => c.Guid)))
                    {
                        File.WriteAllLines(Path.Combine(package.DirectoryPath, "alignment-report.txt"), report);
                        throw new InvalidOperationException("Source-confirmed GUID set changed since preflight: " +
                            Path.GetFileName(link.SourcePath) + ". The viewer was not changed.");
                    }
                }
                link.Controls = matched;
            }
            package.VerifySources();
            package.WriteManifest();
            File.WriteAllLines(Path.Combine(package.DirectoryPath, "alignment-report.txt"), report);
            if (package.HostControls.Count < 4 || Active(package).Any(l => l.Controls.Count < 4))
                throw new InvalidOperationException("Not enough source-confirmed control GUIDs. See alignment-report.txt; the viewer was not changed.");
            using (var client = new SuiteMcpClient(executable))
            {
                client.RequireTools("open_file", "list_models", "find_elements", "place_model");
                if (update)
                {
                    var previous = Previous(package);
                    client.VerifyModels(previous.ModelPaths()); // unique previous host filename identifies the session
                    // A host export gets a new filename; replace rather than add.
                    client.Call("place_model", new { action = "replace", model = Path.GetFileName(previous.HostIfcPath),
                        path = package.HostIfcPath }, 90);
                    report.Add("Host replaced.");
                    foreach (var link in Active(package))
                    {
                        var old = Active(previous).Single(x => x.InstanceUniqueId == link.InstanceUniqueId);
                        if (!string.Equals(old.SourcePath, link.SourcePath, StringComparison.OrdinalIgnoreCase) || old.Sha256 != link.Sha256)
                        {
                            client.Call("place_model", new { action = "replace", model = Path.GetFileName(old.SourcePath),
                                path = link.SourcePath }, 90);
                            report.Add("IFC replaced: " + Path.GetFileName(link.SourcePath));
                        }
                        else report.Add("IFC retained: " + Path.GetFileName(link.SourcePath));
                    }
                    client.VerifyModels(package.ModelPaths());
                }
                else client.OpenFederation(package.ModelPaths());

                try
                {
                    Align(client, package, report);
                    package.VerifySources();
                    if (Digest(package.HostIfcPath) != package.HostSha256)
                        throw new IOException("Host IFC changed during transfer.");
                    foreach (var link in Active(package))
                        if (Digest(link.SourcePath) != link.Sha256)
                            throw new IOException("IFC changed during transfer: " + Path.GetFileName(link.SourcePath));
                    // Success is deliberately limited to the currently matched controls, not a clash certification.
                    File.WriteAllText(LastPath(package), Json.Create().Serialize(package));
                    report.Add("Matched control centres agree within 10 mm. Review alignment manually before relying on clashes.");
                }
                finally
                {
                    File.WriteAllLines(Path.Combine(package.DirectoryPath, "alignment-report.txt"), report);
                }
            }

            return string.Join("\n", report);
        }

        private static List<ControlElement> Confirm(string path, IEnumerable<ControlElement> controls,
            HashSet<string> confirmed, List<string> report)
        {
            var items = (controls ?? Enumerable.Empty<ControlElement>()).ToList();
            report.Add(Path.GetFileName(path) + ": " + confirmed.Count + "/" + items.Count + " controls confirmed in source IFC");
            return items.Where(x => confirmed.Contains(x.Guid)).ToList();
        }

        private sealed class Match
        {
            internal ControlElement Control;
            internal double[] Scene;
        }

        private static List<Match> MatchControls(SuiteMcpClient client, IEnumerable<ControlElement> controls)
        {
            var result = new List<Match>();
            foreach (var control in controls ?? Enumerable.Empty<ControlElement>())
            {
                var response = client.Call("find_elements", new
                {
                    where = new Dictionary<string, string> { { "GlobalId", control.Guid } },
                    details = true, limit = 10
                }, 75);
                // The Suite uses case-insensitive contains. Require exact, case-sensitive unique
                // GlobalId ourselves; if the search is truncated, it cannot prove uniqueness.
                if (response.ContainsKey("truncated") && Equals(response["truncated"], true)) continue;
                var found = SuiteMcpClient.AsArray(response["elements"]).Select(SuiteMcpClient.AsObject)
                    .Where(e =>
                    {
                        var props = SuiteMcpClient.AsObject(e["properties"]);
                        return props.Any(p => p.Key.Equals("GlobalId", StringComparison.OrdinalIgnoreCase)
                            && Equals(p.Value, control.Guid));
                    }).ToArray();
                if (found.Length != 1 || !found[0].ContainsKey("bounds")) continue;
                var bounds = SuiteMcpClient.AsObject(found[0]["bounds"]);
                if (!bounds.ContainsKey("center")) continue;
                var center = SuiteMcpClient.AsArray(bounds["center"]).Select(x => Convert.ToDouble(x)).ToArray();
                if (center.Length != 3 || center.Any(x => double.IsNaN(x) || double.IsInfinity(x))) continue;
                result.Add(new Match { Control = control, Scene = center });
            }
            return result;
        }

        private static RigidPlacement HostFrame(SuiteMcpClient client, CoordinationPackage package)
        {
            return RigidPlacement.Fit(MatchControls(client, package.HostControls).Select(m =>
                new PointPair { From = m.Control.HostCenterMetres, To = m.Scene }).ToList());
        }

        private static List<PointPair> LinkPairs(SuiteMcpClient client, LinkRecord link, RigidPlacement host)
        {
            return MatchControls(client, link.Controls).Select(m => new PointPair
                { From = m.Scene, To = host.Map(m.Control.HostCenterMetres) }).ToList();
        }

        private static void Align(SuiteMcpClient client, CoordinationPackage package, List<string> report)
        {
            // Validate every fit before applying any link transformation.
            var host = HostFrame(client, package);
            report.Add("Host control fit: " + host.Count + " matches; max residual " + Mm(host.MaxError));
            foreach (var link in Active(package))
            {
                var fit = RigidPlacement.Fit(LinkPairs(client, link, host));
                report.Add("Preflight " + Path.GetFileName(link.SourcePath) + ": " + fit.Count + " matches; fit residual " + Mm(fit.MaxError));
            }
            foreach (var link in Active(package))
            {
                // A scene may recenter when a model moves: refresh host and current link frames.
                host = HostFrame(client, package);
                var pairs = LinkPairs(client, link, host);
                var fit = RigidPlacement.Fit(pairs);
                if (pairs.Max(x => RigidPlacement.Distance(x.From, x.To)) <= RigidPlacement.ToleranceMetres)
                {
                    report.Add("Already aligned: " + Path.GetFileName(link.SourcePath));
                    continue;
                }
                var a = RigidPlacement.Mean(pairs.Select(x => x.From));
                var b = new[] { a[0] + 2.0, a[1], a[2] }; // synthetic pair expresses the fitted rigid transform
                client.Call("place_model", new { action = "align", model = Path.GetFileName(link.SourcePath),
                    pairs = new[] { new { from = a, to = fit.Map(a) }, new { from = b, to = fit.Map(b) } } }, 75);
                report.Add("Placement applied: " + Path.GetFileName(link.SourcePath));
            }
            // Fresh reads after all operations, including any global scene recentering.
            host = HostFrame(client, package);
            foreach (var link in Active(package))
            {
                var pairs = LinkPairs(client, link, host);
                RigidPlacement.Fit(pairs); // require enough spread and unique matches again
                var residual = pairs.Max(x => RigidPlacement.Distance(x.From, x.To));
                report.Add("Post-check " + Path.GetFileName(link.SourcePath) + ": " + pairs.Count + " matches; max " + Mm(residual));
                if (residual > RigidPlacement.ToleranceMetres)
                    throw new InvalidOperationException("Applied placement failed independent reread: " + Path.GetFileName(link.SourcePath));
            }
        }

        private static string Mm(double value) => (value * 1000).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " mm";
    }
}
