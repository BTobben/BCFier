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
                bool selectOnly;
                using (var form = new DiagnosticForm(doc, inventory, ui.Selection.GetElementIds().Select(id => id.Value), folder))
                {
                    if (form.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                    ids = form.IncludedIds; basis = form.SelectedView; selectOnly = form.SelectOnly;
                }
                if (selectOnly)
                {
                    ui.Selection.SetElementIds(ids.Select(id => new ElementId(id)).ToList());
                    TaskDialog.Show("Open BIM Suite", ids.Length + " candidate elements selected in Revit.\nInventory: " + folder);
                    return Result.Succeeded;
                }
                DiagnosticExport.Run(doc, inventory, ids, basis, folder);
                TaskDialog.Show("Open BIM Suite — diagnostics", "Diagnostic export returned successfully. No models sent.\n" +
                    "This IFC is deliberately filtered; inspect the visibility report before interpreting the result.\n\n" + folder);
                return Result.Succeeded;
            }
            catch (Exception ex) { message = ex.Message + (folder == null ? "" : "\nDiagnostics: " + folder); return Result.Failed; }
            finally { OperationGate.Exit(); }
        }
    }

    internal static class DiagnosticExport
    {
        // Metadata only: no solid, tessellation or bounding-box queries during inventory.
        internal static DiagnosticElement[] Inventory(Document doc)
        {
            var types = new Dictionary<long, ElementType>();
            var worksets = new Dictionary<int, string>();
            return RevitElements.Physical(doc).Select(e =>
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
                    Workset = workset, Class = e.GetType().Name
                };
            }).OrderBy(e => e.Id).ToArray();
        }

        internal static void Run(Document doc, DiagnosticElement[] inventory, long[] included, View3D basis, string folder)
        {
            var include = new HashSet<long>(included);
            DiagnosticPlan.WriteInventory(Path.Combine(folder, "requested-included.csv"), inventory.Where(e => include.Contains(e.Id)));
            DiagnosticPlan.WriteInventory(Path.Combine(folder, "requested-excluded.csv"), inventory.Where(e => !include.Contains(e.Id)));
            var result = Path.Combine(folder, "result.txt");
            Action<string> note = line => File.AppendAllText(result, DateTime.UtcNow.ToString("o") + " | " + line + Environment.NewLine);
            note("Host: " + doc.Title + " | " + doc.PathName);
            note("Requested candidate count: " + included.Length + " / " + inventory.Length + "; base view: " + (basis?.Name ?? "new orthographic coordination view"));
            note("Diagnostic only; candidate inventory is not IFC exporter traversal order. No Suite transfer or reusable host cache.");
            string[] assemblies = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.IndexOf("IFC", StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(a => a.FullName).ToArray();
            note("IFC assemblies: " + string.Join(" | ", assemblies));
            using (var group = new TransactionGroup(doc, "Open BIM Suite - reversible diagnostic view"))
            {
                if (group.Start() != TransactionStatus.Started) throw new InvalidOperationException("Cannot start diagnostic transaction group.");
                try
                {
                    View3D view;
                    using (var tx = new Transaction(doc, "Create filtered diagnostic view"))
                    {
                        if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException("Cannot start diagnostic view transaction.");
                        if (basis != null)
                        {
                            if (basis.IsTemporaryHideIsolateActive() || !basis.CanViewBeDuplicated(ViewDuplicateOption.Duplicate))
                                throw new InvalidOperationException("Choose a duplicable 3D view without temporary hide/isolate.");
                            view = (View3D)doc.GetElement(basis.Duplicate(ViewDuplicateOption.Duplicate));
                            // Remove template association but keep the duplicate's current settings.
                            view.ViewTemplateId = ElementId.InvalidElementId;
                        }
                        else
                        {
                            var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                                .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
                            if (type == null) throw new InvalidOperationException("No 3D view family type available.");
                            view = View3D.CreateIsometric(doc, type.Id);
                            view.ViewTemplateId = ElementId.InvalidElementId;
                            view.IsSectionBoxActive = false;
                            view.DetailLevel = ViewDetailLevel.Fine;
                            view.get_Parameter(BuiltInParameter.VIEW_DISCIPLINE).Set((int)ViewDiscipline.Coordination);
                            var activePhase = doc.ActiveView?.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId();
                            var phase = activePhase != null && doc.GetElement(activePhase) is Phase ? activePhase : doc.Phases.Cast<Phase>().LastOrDefault()?.Id;
                            var phaseParameter = view.get_Parameter(BuiltInParameter.VIEW_PHASE);
                            if (phase != null && phaseParameter != null && !phaseParameter.IsReadOnly) phaseParameter.Set(phase);
                        }
                        view.Name = "BCFier Diagnostic " + Guid.NewGuid().ToString("N").Substring(0, 10);
                        doc.Regenerate();
                        var hide = new List<ElementId>();
                        var cannot = new List<long>();
                        foreach (var e in inventory.Where(e => !include.Contains(e.Id)))
                        {
                            var element = doc.GetElement(new ElementId(e.Id));
                            if (element == null || element.IsHidden(view)) continue;
                            if (element.CanBeHidden(view)) hide.Add(element.Id);
                            else cannot.Add(e.Id);
                        }
                        // One bulk hide is intentional: if Revit rejects it, abort rather than silently
                        // exporting an unfiltered model. Group members may be unhideable or leak.
                        if (hide.Count != 0) view.HideElements(hide);
                        doc.Regenerate();
                        File.WriteAllLines(Path.Combine(folder, "unhideable-ids.txt"), cannot.Select(id => id.ToString(CultureInfo.InvariantCulture)));
                        if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Diagnostic view could not be committed.");
                    }
                    var visible = new HashSet<long>(RevitElements.Physical(doc, view).Select(e => e.Id.Value));
                    var leaked = inventory.Where(e => !include.Contains(e.Id) && visible.Contains(e.Id)).ToArray();
                    var missing = inventory.Where(e => include.Contains(e.Id) && !visible.Contains(e.Id)).ToArray();
                    DiagnosticPlan.WriteInventory(Path.Combine(folder, "view-candidates.csv"), inventory.Where(e => visible.Contains(e.Id)));
                    DiagnosticPlan.WriteInventory(Path.Combine(folder, "excluded-but-view-candidates.csv"), leaked);
                    DiagnosticPlan.WriteInventory(Path.Combine(folder, "included-but-not-view-candidates.csv"), missing);
                    note("View candidate count: " + visible.Count + "; requested exclusions still in view candidate collector: " + leaked.Length + "; requested inclusions absent: " + missing.Length);
                    note("View collector is approximate: occlusion, phase, worksets, dependencies and exporter rules may change actual IFC contents.");
                    if (!included.Any(visible.Contains)) throw new InvalidOperationException("None of the requested elements are candidates in the diagnostic view. Try a different base view/phase.");
                    if (leaked.Length != 0 || missing.Length != 0)
                    {
                        var confirm = new TaskDialog("Open BIM Suite — diagnostic visibility") {
                            MainInstruction = leaked.Length + " excluded candidates still reported; " + missing.Length + " included candidates absent.",
                            MainContent = "Groups, non-hideable elements or view rules may contribute extra geometry. " +
                                "Review the visibility CSV reports. This cannot prove a strict isolated export. Continue with an approximate diagnostic only?\n" + folder,
                            CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.Cancel,
                            DefaultButton = TaskDialogResult.Cancel
                        };
                        if (confirm.Show() != TaskDialogResult.Yes) throw new OperationCanceledException("Diagnostic cancelled because exclusions are not strict.");
                    }
                    var phaseId = view.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId();
                    note("Starting IFC4 Reference View export; phase ID: " + phaseId?.Value);
                    var filename = "diagnostic.ifc";
                    using (var options = CoordinationPackage.HostOptions(view, phaseId?.Value.ToString(CultureInfo.InvariantCulture)))
                    using (var tx = new Transaction(doc, "Diagnostic IFC export"))
                    {
                        if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException("Cannot start IFC export transaction.");
                        bool success;
                        try
                        {
                            using (var progress = ExportProgress.Begin(Path.Combine(folder, "export-progress.log"), "diagnostic host"))
                            { success = doc.Export(folder, filename, options); progress.Completed(success); }
                        }
                        finally
                        {
                            if (tx.RollBack() != TransactionStatus.RolledBack) throw new InvalidOperationException("IFC export transaction failed to roll back.");
                        }
                        if (!success || !File.Exists(Path.Combine(folder, filename)) || new FileInfo(Path.Combine(folder, filename)).Length == 0)
                            throw new IOException("Revit did not produce the diagnostic IFC.");
                    }
                    note("Export completed; output: " + Path.Combine(folder, filename));
                }
                catch (Exception ex) { note("FAILED or cancelled: " + ex.Message); throw; }
                finally
                {
                    if (group.RollBack() != TransactionStatus.RolledBack) throw new InvalidOperationException("Diagnostic transaction group did not roll back; inspect model before saving.");
                    note("Diagnostic view and export transactions rolled back. No model save/sync performed.");
                }
            }
        }
    }
}
