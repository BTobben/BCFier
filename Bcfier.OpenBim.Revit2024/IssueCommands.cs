using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using UI = System.Windows.Forms;

namespace Bcfier.OpenBim.Revit2024
{
    [Transaction(TransactionMode.Manual)]
    public sealed class PullBcfCommand : IExternalCommand
    {
        internal static string Folder => Path.Combine(LocalSettings.Root, "Issues");
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            if (!OperationGate.TryEnter()) return Result.Cancelled;
            bool started = false;
            try
            {
                var exe = LocalSettings.Read();
                if (!File.Exists(exe)) exe = LocalSettings.Choose();
                if (exe == null) return Result.Cancelled;
                Directory.CreateDirectory(Folder);
                var target = Path.Combine(Folder, "Suite-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")
                    + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".bcfzip");
                Task.Run(() =>
                {
                    string outcome;
                    try
                    {
                        using (var client = new SuiteMcpClient(exe))
                            client.Call("collab_bcf", new { action = "save", path = target, version = "2.1" }, 90);
                        var topics = BcfArchive.Read(target);
                        outcome = topics.Count + " BCF topics exported.\nUse Open issues in Revit:\n" + target;
                    }
                    catch (Exception ex) { outcome = "BCF export failed or invalid: " + ex.Message; }
                    finally { OperationGate.Exit(); }
                    UI.MessageBox.Show(outcome, "Open BIM Suite");
                });
                started = true;
                return Result.Succeeded;
            }
            catch (Exception ex) { message = ex.Message; return Result.Failed; }
            finally { if (!started) OperationGate.Exit(); }
        }
    }

    internal sealed class IssuePicker : UI.Form
    {
        private readonly UI.ListBox issues = new UI.ListBox { Dock = DockStyle.Fill };
        private readonly UI.ComboBox views = new UI.ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly UI.TextBox detail = new UI.TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
        private readonly UI.Button go = new UI.Button { Text = "Go to issue", AutoSize = true, DialogResult = DialogResult.OK };
        internal BcfTopic Topic => issues.SelectedItem as BcfTopic;
        internal BcfView Viewpoint => views.SelectedItem as BcfView;

        internal IssuePicker(List<BcfTopic> topics)
        {
            Text = "BCFier — Open BIM Suite issues";
            Width = 860; Height = 580; StartPosition = FormStartPosition.CenterScreen;
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 54));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var close = new UI.Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
            buttons.Controls.Add(go); buttons.Controls.Add(close);
            grid.Controls.Add(issues, 0, 0); grid.Controls.Add(views, 0, 1);
            grid.Controls.Add(detail, 0, 2); grid.Controls.Add(buttons, 0, 3);
            Controls.Add(grid); AcceptButton = go; CancelButton = close;
            issues.SelectedIndexChanged += (sender, args) =>
            {
                views.Items.Clear();
                if (Topic == null) return;
                views.Items.AddRange(Topic.Views.Cast<object>().ToArray());
                views.SelectedIndex = 0;
                detail.Text = Topic.Guid + "\r\n" + Topic.Description;
            };
            views.SelectedIndexChanged += (sender, args) => go.Enabled = Viewpoint != null && Viewpoint.Guids.Length > 0;
            issues.Items.AddRange(topics.Cast<object>().ToArray());
            issues.SelectedIndex = 0;
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class OpenBcfCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                var uiDoc = data.Application.ActiveUIDocument;
                if (uiDoc == null || uiDoc.Document.IsFamilyDocument)
                    throw new InvalidOperationException("Open a Revit project.");
                string file;
                using (var dialog = new OpenFileDialog
                {
                    Title = "Open BCF issues", Filter = "BIM Collaboration Format (*.bcfzip;*.bcf)|*.bcfzip;*.bcf",
                    CheckFileExists = true, InitialDirectory = PullBcfCommand.Folder
                })
                {
                    if (dialog.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                    file = dialog.FileName;
                }
                using (var picker = new IssuePicker(BcfArchive.Read(file)))
                {
                    if (picker.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                    Navigate(uiDoc, picker.Topic, picker.Viewpoint);
                }
                return Result.Succeeded;
            }
            catch (Exception ex) { message = ex.Message; return Result.Failed; }
        }

        private sealed class Match
        {
            internal Element Element;
            internal RevitLinkInstance Link;
            internal Transform Placement;
        }

        private static void Navigate(UIDocument uiDoc, BcfTopic topic, BcfView viewpoint)
        {
            var doc = uiDoc.Document;
            var wanted = new HashSet<string>(viewpoint.Guids, StringComparer.Ordinal);
            var results = wanted.ToDictionary(g => g, g => new List<Match>(), StringComparer.Ordinal);
            Search(doc, null, Transform.Identity, true, wanted, results);
            foreach (var instance in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
            {
                var type = doc.GetElement(instance.GetTypeId()) as RevitLinkType;
                var linked = instance.GetLinkDocument();
                if (linked == null || type == null || type.IsNestedLink) continue;
                // Always try retained IFC GUIDs. Only proven native RVT links may also use
                // Revit export identities; a generated IFC cache has its own unrelated export IDs.
                var record = new LinkRecord { TypeName = type.Name, NativeDocumentKnown = linked.IsModelInCloud,
                    PathHints = CoordinationPackage.ReferenceHints(type, linked, new List<string>()) };
                Search(linked, instance, instance.GetTotalTransform(),
                    IfcLinkSources.Classify(record) == "native-rvt", wanted, results);
            }
            var missing = results.Where(k => k.Value.Count == 0).Select(k => k.Key).ToArray();
            var ambiguous = results.Where(k => k.Value.Count > 1).Select(k => k.Key).ToArray();
            var exact = results.Where(k => k.Value.Count == 1).Select(k => k.Value[0])
                .GroupBy(m => (m.Link?.UniqueId ?? "host") + "|" + m.Element.UniqueId).Select(g => g.First()).ToList();
            var summary = "Issue: " + topic.Title + "\nMatched instances: " + exact.Count +
                "\nMissing GUIDs: " + missing.Length + "\nAmbiguous GUIDs: " + ambiguous.Length;
            if (viewpoint.FromVisibility) summary += "\nNo selection in BCF; using explicit visible exceptions instead.";
            if (exact.Count == 0)
            {
                TaskDialog.Show("No exact matches", summary + "\nNo Revit selection or view was changed.");
                return;
            }

            var confirm = new TaskDialog("Navigate to issue")
            {
                MainInstruction = "Create or reuse the BCFier coordination 3D view?",
                MainContent = summary + "\n\nThis changes only that view's section box and the UI selection. " +
                    "Unmatched or ambiguous GUIDs are not guessed. The original issue/status is not changed.",
                CommonButtons = TaskDialogCommonButtons.Ok | TaskDialogCommonButtons.Cancel,
                DefaultButton = TaskDialogResult.Cancel
            };
            if (confirm.Show() != TaskDialogResult.Ok) return;

            var corners = new List<XYZ>();
            foreach (var match in exact)
            {
                var box = match.Element.get_BoundingBox(null);
                if (box != null && box.Enabled) corners.AddRange(RevitElements.Corners(box, match.Placement));
            }
            if (corners.Count == 0)
            {
                TaskDialog.Show("Open BIM Suite", summary + "\nNo valid element bounding boxes; no view changed.");
                return;
            }
            var margin = UnitUtils.ConvertToInternalUnits(500, UnitTypeId.Millimeters);
            var section = new BoundingBoxXYZ
            {
                Min = new XYZ(corners.Min(p => p.X) - margin, corners.Min(p => p.Y) - margin, corners.Min(p => p.Z) - margin),
                Max = new XYZ(corners.Max(p => p.X) + margin, corners.Max(p => p.Y) + margin, corners.Max(p => p.Z) + margin)
            };
            const string viewName = "BCFier - Coordination Review";
            var view = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .FirstOrDefault(v => !v.IsTemplate && !v.IsPerspective && v.Name == viewName);
            using (var transaction = new Transaction(doc, "BCFier - issue navigation view"))
            {
                if (transaction.Start() != TransactionStatus.Started)
                    throw new InvalidOperationException("Cannot create coordination view.");
                if (view == null)
                {
                    var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                        .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
                    if (type == null) throw new InvalidOperationException("No 3D view type available.");
                    view = View3D.CreateIsometric(doc, type.Id);
                    view.Name = viewName;
                }
                // The user explicitly approved changing this dedicated review view.
                view.SetSectionBox(section);
                view.IsSectionBoxActive = true;
                if (transaction.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Coordination view transaction failed.");
            }
            uiDoc.ActiveView = view;
            var uiView = uiDoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == view.Id);
            uiView?.ZoomToFit();
            try
            {
                var references = exact.Select(m => m.Link == null ? new Reference(m.Element) :
                    new Reference(m.Element).CreateLinkReference(m.Link)).ToList();
                uiDoc.Selection.SetReferences(references);
            }
            catch (Exception ex)
            {
                uiDoc.Selection.SetElementIds(exact.Where(m => m.Link == null).Select(m => m.Element.Id).ToList());
                summary += "\nSome linked references could not be selected. Section box remains available. " + ex.Message;
            }
            TaskDialog.Show("Open BIM Suite", summary);
        }

        private static void Search(Document doc, RevitLinkInstance link, Transform placement, bool native,
            HashSet<string> wanted, Dictionary<string, List<Match>> results)
        {
            foreach (var element in RevitElements.Physical(doc))
            {
                try
                {
                    foreach (var guid in RevitElements.Identities(element, native).Where(wanted.Contains))
                        results[guid].Add(new Match { Element = element, Link = link, Placement = placement });
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
            }
        }
    }
}
