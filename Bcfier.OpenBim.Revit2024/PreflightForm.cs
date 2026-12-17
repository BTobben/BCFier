using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.Revit.DB;

namespace Bcfier.OpenBim.Revit2024
{
    internal sealed class PreflightForm : System.Windows.Forms.Form
    {
        private readonly Document document;
        private readonly CoordinationPackage package;
        private readonly bool inspectOnly, diagnostic, nativeOnly;
        private readonly ComboBox scope = new ComboBox();
        private readonly ListView models = new ListView();
        private readonly TextBox details = new TextBox(), status = new TextBox();
        private readonly CheckBox revision = new CheckBox(), reuse = new CheckBox();
        internal bool AllowHostReuse => reuse.Checked && SelectedView == null;
        private readonly Button choose = new Button(), proceed = new Button(), close = new Button();
        private View3D[] views;
        internal View3D SelectedView => scope.SelectedIndex > 0 ? views[scope.SelectedIndex - 1] : null;

        internal PreflightForm(Document doc, CoordinationPackage plan, bool inspect, bool hostDiagnostic, bool update, bool nativeOnly = false)
        {
            document = doc;
            package = plan;
            inspectOnly = inspect;
            diagnostic = hostDiagnostic;
            this.nativeOnly = nativeOnly;
            Text = update ? "Open BIM Suite — update preflight" : "Open BIM Suite — model preflight";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new System.Drawing.Size(1080, 660);
            MinimumSize = new System.Drawing.Size(800, 570);
            Font = SystemFonts.MessageBoxFont;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 9 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            Controls.Add(layout);

            layout.Controls.Add(new Label { Text = "Host: " + package.HostTitle + "  |  Preflight " +
                (package.PreflightMilliseconds / 1000d).ToString("F1") + " s  |  No IFC export started.", Dock = DockStyle.Fill, AutoEllipsis = true }, 0, 0);
            views = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .Where(v => !v.IsTemplate && !v.IsPerspective).OrderBy(v => v.Name).ToArray();
            scope.DropDownStyle = ComboBoxStyle.DropDownList;
            scope.Dock = DockStyle.Fill;
            scope.Items.Add("Full model (host IFC; links excluded from export)");
            foreach (var v in views) scope.Items.Add("Coordination view: " + v.Name);
            scope.SelectedIndex = 0;
            scope.Enabled = !nativeOnly;
            // Do not infer export scope from the currently active sheet, or silently change the previous update scope.
            if (update)
            {
                try
                {
                    var previous = FederationTransfer.Previous(package, false, true);
                    if (previous.ExportViewUniqueId != null)
                    {
                        int index = Array.FindIndex(views, v => v.UniqueId == previous.ExportViewUniqueId);
                        if (index >= 0) scope.SelectedIndex = index + 1;
                    }
                }
                catch (InvalidOperationException) { }
                catch (IOException) { }
            }
            layout.Controls.Add(scope, 0, 1);

            models.Dock = DockStyle.Fill;
            models.View = System.Windows.Forms.View.Details;
            models.FullRowSelect = true;
            models.MultiSelect = false;
            models.HideSelection = false;
            models.Columns.Add("Model", 225);
            models.Columns.Add("Action", 190);
            models.Columns.Add("IFC source / revision (UTC)", 550);
            layout.Controls.Add(models, 0, 2);

            choose.Text = "Select IFC source…";
            choose.AutoSize = true;
            choose.Anchor = AnchorStyles.Left;
            choose.Enabled = false;
            layout.Controls.Add(choose, 0, 3);

            details.Multiline = true;
            details.ReadOnly = true;
            details.ScrollBars = ScrollBars.Both;
            details.WordWrap = false;
            details.Dock = DockStyle.Fill;
            layout.Controls.Add(details, 0, 4);
            status.Multiline = true;
            status.ReadOnly = true;
            status.ScrollBars = ScrollBars.Vertical;
            status.Dock = DockStyle.Fill;
            layout.Controls.Add(status, 0, 5);

            revision.Text = "I have verified that the selected IFCs represent the loaded link revisions (reload updated links first). "
                + "Matching GUIDs and file timestamps alone cannot certify revision parity.";
            revision.Dock = DockStyle.Fill;
            revision.AutoSize = false;
            revision.Visible = !inspectOnly && !diagnostic;
            layout.Controls.Add(revision, 0, 6);
            reuse.Text = "Reuse a verified unchanged full-model host IFC from this Revit session (if available).";
            reuse.Checked = !diagnostic;
            reuse.Visible = !inspectOnly && !nativeOnly;
            reuse.Dock = DockStyle.Fill;
            layout.Controls.Add(reuse, 0, 7);
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
            close.Text = inspectOnly ? "Close" : "Cancel";
            close.DialogResult = DialogResult.Cancel;
            close.AutoSize = true;
            buttons.Controls.Add(close);
            if (!inspectOnly)
            {
                proceed.Text = nativeOnly ? "Export native RVT links only" : diagnostic ? "Export host for diagnosis" : update ? "Export host and update" : "Export host and send";
                proceed.AutoSize = true;
                buttons.Controls.Add(proceed);
            }
            layout.Controls.Add(buttons, 0, 8);
            CancelButton = close;
            models.SelectedIndexChanged += (_, __) => ShowDetails();
            choose.Click += (_, __) => ChooseSource();
            scope.SelectedIndexChanged += (_, __) => RefreshStatus();
            revision.CheckedChanged += (_, __) => RefreshStatus();
            proceed.Click += (_, __) => Accept();
            RefreshRows(null);
        }

        private LinkRecord SelectedLink => models.SelectedItems.Count == 1 ? models.SelectedItems[0].Tag as LinkRecord : null;

        private void RefreshRows(LinkRecord selected)
        {
            models.BeginUpdate();
            models.Items.Clear();
            models.Items.Add(new ListViewItem(new[] { package.HostTitle + " (host)", nativeOnly ? "Skip host" : "Export or verified reuse",
                nativeOnly ? "Native RVT links only" : "No link geometry is re-exported" }));
            foreach (var link in package.Links)
            {
                string action = !link.Loaded || link.Nested ? "Skip — unloaded/nested" :
                    link.Kind == "ifc" ? link.OriginalKind == "native-rvt" ? "Reuse native RVT IFC" : "Reuse original IFC" :
                    link.Kind == "native-rvt-export" ? "Export loaded RVT" :
                    link.Kind == "native-rvt" ? "Separate RVT IFC needed" : "Resolve IFC source";
                if (link.Kind == "ifc" && link.SourceSampleCount > 0)
                    action += " (" + link.ConfirmedSourceControls + "/" + link.SourceSampleCount + ")";
                var row = new ListViewItem(new[] { link.InstanceName, action,
                    (link.SourcePath ?? link.SourceResolution ?? "") +
                    (link.SourceLastWriteUtc == null ? "" : " | " + link.SourceLastWriteUtc) }) { Tag = link };
                models.Items.Add(row);
                if (link == selected) row.Selected = true;
            }
            models.EndUpdate();
            ShowDetails();
            RefreshStatus();
        }

        private void ShowDetails()
        {
            var link = SelectedLink;
            choose.Enabled = link != null && link.Loaded && !link.Nested;
            details.Text = link == null ? "Choose a model above for source details. Original IFCs are reused. Loaded native RVTs are exported separately if a verified cache is unavailable." :
                "Source resolution: " + link.SourceResolution +
                "\r\nSource: " + (link.SourcePath ?? "(unresolved)") +
                "\r\nTiming: Revit sampling " + (link.SampleMilliseconds / 1000d).ToString("F1") +
                    " s; source check " + (link.SourceCheckMilliseconds / 1000d).ToString("F1") +
                    " s; total " + (link.LinkPreflightMilliseconds / 1000d).ToString("F1") + " s" +
                    (link.SourceScanMemoized ? " (preliminary scan memo)" : "") +
                "\r\nFile bytes / UTC modification: " + link.SourceBytes + " / " + link.SourceLastWriteUtc +
                (link.OriginalKind != "native-rvt" ? "" :
                    "\r\nNative loaded revision: " + link.NativeRevision + " | Phase: " + link.NativeExportPhase +
                    "\r\nNative export state: " + link.NativeExportState) +
                "\r\nCache: " + (link.CachePath ?? "(not exposed)") + " | " + link.CacheLastWriteUtc +
                "\r\nSHA-256: " + link.Sha256 +
                (link.MissingSourceControlGuids?.Length > 0
                    ? "\r\nAbsent sampled GUIDs (not used for alignment): " +
                        string.Join("\r\n", link.MissingSourceControlGuids.Select(g =>
                    {
                        var ctrl = (link.Controls ?? new System.Collections.Generic.List<ControlElement>()).FirstOrDefault(c => c.Guid == g);
                        return g + (ctrl == null ? "" : " — " + ctrl.CategoryName + " / " + ctrl.ElementClass +
                            " — Revit " + ctrl.UniqueId);
                    })) : "") +
                "\r\nReference hints:\r\n" + string.Join("\r\n", link.PathHints ?? new string[0]) +
                "\r\n" + string.Join("\r\n", link.ReferenceWarnings ?? new string[0]);
        }

        private void ChooseSource()
        {
            var link = SelectedLink;
            if (link == null) return;
            using (var file = new OpenFileDialog { Filter = "IFC model (*.ifc;*.ifczip)|*.ifc;*.ifczip", CheckFileExists = true,
                Title = link.OriginalKind == "native-rvt" ? "Select the separately exported IFC of this native RVT revision" : "Select the actual loaded IFC source" })
            {
                if (File.Exists(link.SourcePath)) file.FileName = link.SourcePath;
                if (file.ShowDialog(this) != DialogResult.OK) return;
                if (!IfcLinkSources.Assign(package.HostDocumentPath, link, file.FileName, "User-selected IFC", true))
                {
                    MessageBox.Show(this, link.SourceError, "Source rejected", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    package.WriteManifest();
                    return;
                }
                try { SourceMappings.Save(package, link); }
                catch (IOException ex) { MessageBox.Show(this, "Source accepted for this run, but could not save the hint: " + ex.Message); }
                catch (UnauthorizedAccessException ex) { MessageBox.Show(this, "Source accepted for this run, but could not save the hint: " + ex.Message); }
                if (link.OriginalKind == "native-rvt") link.NativeExportState = "User-selected separate IFC";
                revision.Checked = false;
                package.WriteManifest();
                RefreshRows(link);
            }
        }

        private void RefreshStatus()
        {
            var blockers = package.TransferBlockers(true);
            reuse.Enabled = SelectedView == null;
            bool temporary = SelectedView != null && SelectedView.IsTemporaryHideIsolateActive();
            bool needsRevision = package.Links.Any(l => l.Loaded && !l.Nested);
            int partial = package.Links.Count(l => l.Kind == "ifc" && l.MissingSourceControlGuids?.Length > 0);
            status.Text = (partial == 0 ? "" : partial + " source(s) have partial GUID matches; absent GUIDs are excluded from alignment. ") +
                (blockers.Length == 0 ? "Source paths ready. " : string.Join("\r\n", blockers) + "\r\n") +
                (nativeOnly ? "" : SelectedView == null ? "Full-model host export." : "Filtered host only; links remain complete. Hidden host geometry may be missing from clash results.") +
                (temporary ? " Disable temporary hide/isolate; permanently hide elements instead." : "") +
                (nativeOnly ? " Only pending native RVT links will be exported. No host export." :
                    diagnostic ? " Diagnostic export is not a complete federation; nothing is sent." : "");
            proceed.Enabled = nativeOnly ? package.Links.Any(l => l.Kind == "native-rvt-export") :
                !temporary && (diagnostic || (blockers.Length == 0 && (!needsRevision || revision.Checked)));
        }

        private void Accept()
        {
            try
            {
                if (!diagnostic && package.TransferBlockers(true).Length != 0)
                    throw new InvalidOperationException("Resolve all loaded direct link sources before transferring.");
                if (!diagnostic && package.Links.Any(l => l.Loaded && !l.Nested) && !revision.Checked)
                    throw new InvalidOperationException("Verify the loaded link revisions first.");
                if (!nativeOnly) package.SetScope(document, SelectedView);
                package.SourceRevisionsConfirmedByUser = revision.Checked;
                package.WriteManifest();
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Preflight", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }
}
