using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.Attributes;
using System.Windows.Forms;

namespace Bcfier.OpenBim.Revit2024
{
    [Transaction(TransactionMode.Manual)]
    public sealed class ExportDiagnosticsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            if (!OperationGate.TryEnter()) return Result.Cancelled;
            string folder = null;
            try
            {
                var ui = data.Application.ActiveUIDocument;
                var doc = ui?.Document;
                if (doc == null || doc.IsFamilyDocument || doc.IsLinked || doc.IsReadOnly || doc.IsModifiable)
                    throw new InvalidOperationException("Open an editable project outside a transaction.");
                folder = Path.Combine(LocalSettings.Root, "Diagnostics", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                var inventory = DiagnosticExport.Inventory(doc);
                DiagnosticPlan.WriteInventory(Path.Combine(folder, "inventory.csv"), inventory);
                long[] ids;
                View3D basis;
                bool selectOnly, excludeCad;
                PreparedIfcSetup setup;
                using (var form = new DiagnosticForm(doc, inventory, ui.Selection.GetElementIds().Select(id => id.Value), folder))
                {
                    if (form.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                    ids = form.IncludedIds; basis = form.SelectedView; selectOnly = form.SelectOnly; excludeCad = form.ExcludeCad; setup = form.ExportSetup;
                }
                if (selectOnly)
                {
                    ui.Selection.SetElementIds(ids.Select(id => new ElementId(id)).ToList());
                    TaskDialog.Show("Open BIM Suite", ids.Length + " candidate elements selected in Revit.\nInventory: " + folder);
                    return Result.Succeeded;
                }
                string identityResult = DiagnosticExport.Run(doc, inventory, ids, basis, excludeCad, setup, folder);
                TaskDialog.Show("Open BIM Suite — diagnostics", "Diagnostic export returned successfully. No models sent.\n" +
                    "This IFC is deliberately filtered. " + identityResult + "\nInspect the ID and result logs before interpreting the result.\n\n" + folder);
                return Result.Succeeded;
            }
            catch (Exception ex) { message = ex.Message + (folder == null ? "" : "\nDiagnostics: " + folder); return Result.Failed; }
            finally { OperationGate.Exit(); }
        }
    }

    internal static class DiagnosticExport
    {
        // Metadata only: no solid, tessellation or bounding-box queries during inventory.
        internal static DiagnosticElement[] Inventory(Document doc) => Metadata(doc, RevitElements.Physical(doc));

        internal static DiagnosticElement[] Metadata(Document doc, IEnumerable<Element> elements)
        {
            var types = new Dictionary<long, ElementType>();
            var worksets = new Dictionary<int, string>();
            return elements.Select(e =>
            {
                var id = e.GetTypeId();
                ElementType type;
                if (!types.TryGetValue(id.Value, out type))
                    types[id.Value] = type = doc.GetElement(id) as ElementType;
                string workset;
                if (!worksets.TryGetValue(e.WorksetId.IntegerValue, out workset))
                    worksets[e.WorksetId.IntegerValue] = workset = doc.GetWorksetTable().GetWorkset(e.WorksetId)?.Name ?? "(none)";
                return new DiagnosticElement {
                    Id = e.Id.Value, UniqueId = e.UniqueId, Category = e.Category?.Name ?? "(none)",
                    Family = type?.FamilyName ?? e.GetType().Name, Type = type?.Name ?? "(no type)",
                    Workset = workset, Class = e.GetType().Name, IsCad = e is ImportInstance
                };
            }).OrderBy(e => e.Id).ToArray();
        }

        internal static string Run(Document doc, DiagnosticElement[] inventory, long[] included, View3D basis, bool excludeCad, PreparedIfcSetup setup, string folder)
        {
            var option = ExportPolicy.IdOption(included);
            var include = new HashSet<long>(included);
            var available = new HashSet<long>(RevitElements.Physical(doc, basis, excludeCad).Select(e => e.Id.Value));
            if (!include.IsSubsetOf(available))
                throw new InvalidOperationException("The selected candidate scope changed or contains hidden/excluded CAD elements. No export started.");
            DiagnosticPlan.WriteInventory(Path.Combine(folder, "requested-included.csv"), inventory.Where(e => include.Contains(e.Id)));
            DiagnosticPlan.WriteInventory(Path.Combine(folder, "requested-excluded.csv"), inventory.Where(e => !include.Contains(e.Id)));
            DiagnosticPlan.WriteInventory(Path.Combine(folder, "scope-candidates.csv"), inventory.Where(e => available.Contains(e.Id)));
            File.WriteAllText(Path.Combine(folder, "direct-export-option.txt"), option.Key + "=" + option.Value);
            var result = Path.Combine(folder, "result.txt");
            Action<string> note = line => File.AppendAllText(result, DateTime.UtcNow.ToString("o") + " | " + line + Environment.NewLine);
            note("Host: " + doc.Title + " | " + doc.PathName);
            note("Requested candidate count: " + included.Length + " / " + available.Count + "; view: " + (basis?.Name ?? "none (direct IDs)"));
            note("Direct exporter option: " + option.Key + "; CAD policy: " + (excludeCad ? "exclude project-level imports/links" : "allow") + "; 2D annotations disabled.");
            note("Diagnostic only. Autodesk 2024 exporter consumes explicit IDs; dependent objects/containers may still be exported. No Suite transfer or reusable host cache.");
            note("IFC assemblies: " + string.Join(" | ", AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => a.GetName().Name.IndexOf("IFC", StringComparison.OrdinalIgnoreCase) >= 0).Select(a => a.FullName)));
            try
            {
                if (setup == null) throw new InvalidOperationException("No IFC export setup selected.");
                var prepared = setup.Setup.Prepare(doc, basis);
                if (prepared.Fingerprint != setup.Fingerprint)
                    throw new InvalidOperationException("IFC setup inputs changed after confirmation. No export started.");
                prepared.Write(folder);
                note("Starting IFC export using " + prepared.Setup.Name + "; phase ID: " + prepared.Phase + "; fingerprint: " + prepared.Fingerprint);
                var filename = "diagnostic.ifc";
                string target = Path.Combine(folder, filename);
                using (var options = prepared.Options(doc, basis, included))
                using (var tx = new Transaction(doc, "Diagnostic IFC export (direct IDs)"))
                {
                    if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException("Cannot start IFC export transaction.");
                    bool success;
                    try
                    {
                        using (var progress = ExportProgress.Begin(Path.Combine(folder, "export-progress.log"), "diagnostic host: " + option.Key))
                        { success = doc.Export(folder, filename, options); progress.Completed(success); }
                    }
                    finally
                    {
                        if (tx.RollBack() != TransactionStatus.RolledBack) throw new InvalidOperationException("IFC export transaction failed to roll back.");
                        note("IFC export transaction rolled back; no view created, model saved or synced.");
                    }
                    if (!success || !File.Exists(target) || new FileInfo(target).Length == 0)
                        throw new IOException("Revit did not produce the diagnostic IFC.");
                }
                // Identify whether the requested objects are actually represented using a bounded
                // exact GUID sample. A returned IFC alone can be an empty spatial structure.
                var identityMap = new Dictionary<long, string[]>();
                foreach (long id in included.Take(100))
                {
                    var element = doc.GetElement(new ElementId(id));
                    if (element == null) continue;
                    try { identityMap[id] = RevitElements.Identities(element, true).ToArray(); }
                    catch (Autodesk.Revit.Exceptions.ArgumentException) { identityMap[id] = new string[0]; }
                    catch (Autodesk.Revit.Exceptions.InvalidOperationException) { identityMap[id] = new string[0]; }
                }
                var matched = IfcSourceControls.Confirm(target, identityMap.Values.SelectMany(x => x));
                var confirmedCount = identityMap.Count(kv => kv.Value.Any(matched.Contains));
                File.WriteAllLines(Path.Combine(folder, "requested-identity-check.txt"),
                    new[] { "Exact known GUID check for first " + identityMap.Count + " requested IDs. Missing may mean a non-exported element or generated IFC identity. This is not a geometry check." }
                    .Concat(identityMap.Select(kv => kv.Key + " | " + (kv.Value.Any(matched.Contains) ? "matched" : "not confirmed") + " | " + string.Join(";", kv.Value))));
                if (excludeCad) ExportCandidates.CheckExcludedCad(doc, target, inventory.Where(e => e.IsCad).Select(e => e.Id),
                    Path.Combine(folder, "cad-check.txt"));
                string conclusion = "Requested known GUIDs confirmed for " + confirmedCount + "/" + identityMap.Count +
                    " sampled IDs. " + (confirmedCount == identityMap.Count && identityMap.Count > 0 ? "" : "Inconclusive for unconfirmed objects; inspect the IFC.");
                note(conclusion);
                note("Export completed; output: " + target);
                return conclusion;
            }
            catch (Exception ex) { note("FAILED or cancelled: " + ex.Message); throw; }
        }
    }
}
