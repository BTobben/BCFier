using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.DB;
using Control = System.Windows.Forms.Control;

namespace Bcfier.OpenBim.Revit2024
{
    internal sealed class DiagnosticForm : System.Windows.Forms.Form
    {
        private readonly DiagnosticElement[] inventory;
        private readonly Document document;
        private DiagnosticElement[] available;
        private readonly CheckBox cad = new CheckBox();
        private readonly Dictionary<string, HashSet<long>> viewIds = new Dictionary<string, HashSet<long>>();
        internal bool ExcludeCad => cad.Checked;
        private readonly View3D[] views;
        private readonly ComboBox scope = new ComboBox(), split = new ComboBox(), basis = new ComboBox(), setupList = new ComboBox();
        private string setupNotice;
        internal PreparedIfcSetup ExportSetup { get; private set; }
        private readonly CheckedListBox groups = new CheckedListBox();
        private readonly TextBox ids = new TextBox(), exclude = new TextBox(), details = new TextBox(), search = new TextBox();
        private IGrouping<string, DiagnosticElement>[] grouped = new IGrouping<string, DiagnosticElement>[0];
        internal long[] IncludedIds { get; private set; }
        internal View3D SelectedView => basis.SelectedIndex > 0 ? views[basis.SelectedIndex - 1] : null;
        internal bool SelectOnly { get; private set; }

        internal DiagnosticForm(Document doc, DiagnosticElement[] elements, IEnumerable<long> selection, string folder)
        {
            inventory = elements;
            document = doc;
            Text = "Open BIM Suite — export diagnostics";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1020, 800); MinimumSize = new Size(860, 680);
            Font = SystemFonts.MessageBoxFont; ShowInTaskbar = false;
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 12 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int i in new[] { 48, 30, 30, 30, 30, 30, 45, 45, 30 }) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, i));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 55)); grid.RowStyles.Add(new RowStyle(SizeType.Percent, 45)); grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            Controls.Add(grid);
            var header = new Label { Dock = DockStyle.Fill, Text = inventory.Length + " host model-element candidates. No link scan or IFC export yet.\r\nDirect IFC Element IDs; optional 3D view scope. Dependencies may still be exported." };
            grid.Controls.Add(header, 0, 0); grid.SetColumnSpan(header, 2);
            views = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>().Where(ExportCandidates.ValidView).OrderBy(v => v.Name).ToArray();
            basis.Items.Add("No view filter (direct IDs; last phase)"); foreach (var v in views) basis.Items.Add("Coordination view: " + v.Name);
            scope.Items.AddRange(new object[] { "All model candidates", "Only listed Element IDs", "Only checked categories", "Only checked families", "Only checked families / types", "Only checked worksets" });
            split.Items.AddRange(new object[] { "Whole subset", "First half (by Element ID)", "Second half (by Element ID)" });
            foreach (var box in new[] { basis, scope, split }) { box.DropDownStyle = ComboBoxStyle.DropDownList; box.SelectedIndex = 0; }
            var preference = ExportPolicy.ReadPreference(LocalSettings.Root, doc.ProjectInformation.UniqueId, doc.PathName);
            int preferred = ExportPolicy.ScopeIndex(preference, (doc.ActiveView as View3D)?.UniqueId, views.Select(v => v.UniqueId).ToArray());
            // Default to direct ID entry, not an all-model diagnostic, if no explicit group is chosen.
            basis.SelectedIndex = Math.Max(0, preferred);
            cad.Text = "Exclude project-level CAD links and imports; embedded family CAD is not filtered.";
            cad.Checked = preference?.ExcludeCad ?? true;
            var setups = IfcSetup.Read(doc, out setupNotice);
            setupList.DropDownStyle = ComboBoxStyle.DropDownList;
            setupList.Items.Add("Choose the IFC export setup (same as File > Export > IFC)");
            setupList.Items.AddRange(setups.Cast<object>().ToArray());
            setupList.SelectedIndex = IfcSetupPolicy.SelectionIndex(preference?.IfcSetupKey, setups.Select(x => x.Key)) + 1;
            Add(grid, "Base view", basis, 1); Add(grid, "IFC export setup", setupList, 2);
            Add(grid, "Include", scope, 3); Add(grid, "Split", split, 4);
            Add(grid, "CAD policy", cad, 5);
            ids.Multiline = exclude.Multiline = true; ids.ScrollBars = exclude.ScrollBars = ScrollBars.Vertical;
            ids.Text = string.Join(", ", selection.Where(id => inventory.Any(e => e.Id == id)).Distinct());
            Add(grid, "Include IDs (ID mode)", ids, 6); Add(grid, "Exclude IDs (always)", exclude, 7);
            Add(grid, "Find groups", search, 8);
            groups.CheckOnClick = true; groups.IntegralHeight = false; Add(grid, "Check groups to include", groups, 9);
            details.Multiline = true; details.ReadOnly = true; details.ScrollBars = ScrollBars.Both; details.WordWrap = false;
            Add(grid, "Preview / ID details", details, 10);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            var export = new Button { Text = "Export diagnostic IFC", AutoSize = true };
            var select = new Button { Text = "Select subset in Revit", AutoSize = true };
            var inspect = new Button { Text = "Preview subset", AutoSize = true };
            var open = new Button { Text = "Open log folder", AutoSize = true };
            buttons.Controls.AddRange(new Control[] { cancel, export, select, inspect, open });
            grid.Controls.Add(buttons, 0, 11); grid.SetColumnSpan(buttons, 2); CancelButton = cancel;
            scope.SelectedIndexChanged += (_, __) => RefreshGroups();
            basis.SelectedIndexChanged += (_, __) => RefreshScope();
            cad.CheckedChanged += (_, __) => RefreshScope();
            // Searching does not discard checked groups: search selects the first text match.
            search.TextChanged += (_, __) => { if (!string.IsNullOrWhiteSpace(search.Text)) { for (int i = 0; i < groups.Items.Count; i++) if (groups.Items[i].ToString().IndexOf(search.Text, StringComparison.CurrentCultureIgnoreCase) >= 0) { groups.SelectedIndex = i; break; } } };
            setupList.SelectedIndexChanged += (_, __) => {
                var setup = setupList.SelectedItem as IfcSetup;
                try { details.Text = setup == null ? setupNotice : setup.Prepare(document, SelectedView).Description; }
                catch (Exception ex) { details.Text = ex.GetBaseException().Message; }
            };
            inspect.Click += (_, __) => Preview();
            export.Click += (_, __) => Accept(false);
            select.Click += (_, __) => Accept(true);
            open.Click += (_, __) => { try { System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\""); } catch (Exception ex) { MessageBox.Show(this, ex.Message); } };
            RefreshScope();
            scope.SelectedIndex = 1;
            details.Text = setupNotice + "\r\nEnter Element IDs separated by spaces, commas or semicolons (64-bit IDs).\r\n" +
                "Preview lists up to 100 requested candidates and details for explicit IDs.\r\nFull inventory: " + folder;
        }
        private static void Add(TableLayoutPanel grid, string label, Control field, int row)
        { grid.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill }, 0, row); field.Dock = DockStyle.Fill; grid.Controls.Add(field, 1, row); }
        private void RefreshScope()
        {
            try
            {
                var view = SelectedView;
                HashSet<long> visible = null;
                if (view != null && !viewIds.TryGetValue(view.UniqueId, out visible))
                    viewIds[view.UniqueId] = visible = new HashSet<long>(RevitElements.Physical(document, view).Select(e => e.Id.Value));
                available = inventory.Where(e => (visible == null || visible.Contains(e.Id)) && (!cad.Checked || !e.IsCad)).ToArray();
                details.Text = "Available candidates: " + available.Length + "/" + inventory.Length + ". Select a group or enter IDs. " +
                    "IDs outside the selected view/CAD scope require changing the scope.";
                RefreshGroups();
            }
            catch (Exception ex)
            {
                available = new DiagnosticElement[0];
                details.Text = ex.Message;
                RefreshGroups();
            }
        }

        private void RefreshGroups()
        {
            groups.Items.Clear(); search.Clear();
            Func<DiagnosticElement, string> key = scope.SelectedIndex == 2 ? (Func<DiagnosticElement, string>)(e => e.Category) :
                scope.SelectedIndex == 3 ? (Func<DiagnosticElement, string>)(e => e.Family) :
                scope.SelectedIndex == 4 ? (Func<DiagnosticElement, string>)(e => e.FamilyType) : (e => e.Workset);
            groups.Enabled = search.Enabled = scope.SelectedIndex >= 2;
            ids.Enabled = scope.SelectedIndex == 1;
            grouped = groups.Enabled ? (available ?? new DiagnosticElement[0]).GroupBy(key).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToArray() : new IGrouping<string, DiagnosticElement>[0];
            foreach (var g in grouped) groups.Items.Add(g.Key + " (" + g.Count() + ")", false);
        }
        private long[] Plan()
        {
            IEnumerable<long> include = scope.SelectedIndex == 0 ? null : scope.SelectedIndex == 1 ? DiagnosticPlan.ParseIds(ids.Text) :
                groups.CheckedIndices.Cast<int>().SelectMany(i => grouped[i]).Select(e => e.Id);
            var omit = DiagnosticPlan.ParseIds(exclude.Text);
            var known = new HashSet<long>(inventory.Select(e => e.Id));
            var unknown = omit.Where(id => !known.Contains(id)).ToArray();
            if (unknown.Length != 0) throw new ArgumentException("Unknown exclusion IDs: " + string.Join(", ", unknown));
            var eligible = new HashSet<long>(available.Select(e => e.Id));
            if (include != null && include.Any(id => !eligible.Contains(id)))
                throw new ArgumentException("Included ID is outside the chosen view/CAD scope, or not in the host inventory. Choose another view or allow CAD.");
            return DiagnosticPlan.Select(available, include, omit.Where(eligible.Contains), split.SelectedIndex);
        }
        private static string Describe(DiagnosticElement e) => e.Id + " | " + e.Category + " | " + e.FamilyType + " | " + e.Workset;
        private void Preview()
        {
            try
            {
                var selected = Plan(); var selectedSet = new HashSet<long>(selected);
                var explicitIds = new HashSet<long>(DiagnosticPlan.ParseIds(exclude.Text).Concat(scope.SelectedIndex == 1 ? DiagnosticPlan.ParseIds(ids.Text) : new long[0]));
                details.Text = "Requested candidates: " + selected.Length + " / " + available.Length + " in selected scope" + "\r\n" +
                    "Explicit ID details:\r\n" + string.Join("\r\n", inventory.Where(e => explicitIds.Contains(e.Id)).Select(Describe)) +
                    "\r\nRequested subset (first 100):\r\n" + string.Join("\r\n", inventory.Where(e => selectedSet.Contains(e.Id)).Take(100).Select(Describe));
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        private void Accept(bool selectOnly)
        {
            try
            {
                var selected = Plan();
                if (!selectOnly)
                {
                    var setup = setupList.SelectedItem as IfcSetup;
                    if (setup == null) throw new InvalidOperationException(setupNotice + " Choose an IFC export setup first.");
                    var prepared = setup.Prepare(document, SelectedView);
                    if (MessageBox.Show(this, "Export " + selected.Length + " requested host candidates using " + ExportPolicy.IdOption(selected).Key +
                        "?\r\n" + prepared.Description + "\r\n\r\nRevit can become unresponsive during IFC export. Save outstanding work first. Nothing will be sent to Suite.", Text,
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                    ExportSetup = prepared;
                }
                IncludedIds = selected; SelectOnly = selectOnly; DialogResult = DialogResult.OK; Close();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }
}
