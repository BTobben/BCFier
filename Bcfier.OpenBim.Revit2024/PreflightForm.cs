using System;
using System.Drawing;
using System.Collections.Generic;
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
        private readonly ComboBox scope = new ComboBox(), setupList = new ComboBox();
        private string setupNotice, setupError;
        private PreparedIfcSetup preparedSetup;
        private IfcSetup SelectedSetup => setupList.SelectedItem as IfcSetup;
        private readonly ListView models = new ListView();
        private readonly TextBox details = new TextBox(), status = new TextBox();
        private readonly CheckBox revision = new CheckBox(), reuse = new CheckBox(), cad = new CheckBox();
        private readonly Label candidateSummary = new Label();
        private readonly Button remember = new Button();
        private readonly Dictionary<string, ExportCandidates> candidateCache = new Dictionary<string, ExportCandidates>();
        private ExportCandidates candidates;
        private string candidateError, policyError;
        private bool HasScope => scope.SelectedIndex >= 1;
        internal bool AllowHostReuse => reuse.Checked && HasScope && SelectedView == null && SelectedSetup?.IsLegacy == true;
        private readonly Button choose = new Button(), proceed = new Button(), close = new Button();
        private View3D[] views;
        internal View3D SelectedView => scope.SelectedIndex >= 2 ? views[scope.SelectedIndex - 2] : null;

        internal PreflightForm(Document doc, CoordinationPackage plan, bool inspect, bool hostDiagnostic, bool update, bool nativeOnly = false)
        {
            document = doc;
            package = plan;
            inspectOnly = inspect;
            diagnostic = hostDiagnostic;
            this.nativeOnly = nativeOnly;
            Text = update ? "Open BIM Suite — update preflight" : "Open BIM Suite — model preflight";
            StartPosition = FormStartPosition.CenterScreen;
            Size = new System.Drawing.Size(1120, 760);
            MinimumSize = new System.Drawing.Size(860, 680);
            Font = SystemFonts.MessageBoxFont;
            ShowInTaskbar = false;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 12 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 48));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            Controls.Add(layout);

            layout.Controls.Add(new Label { Text = "Host: " + package.HostTitle + "  |  Preflight " +
                (package.PreflightMilliseconds / 1000d).ToString("F1") + " s  |  No IFC export started.", Dock = DockStyle.Fill, AutoEllipsis = true }, 0, 0);
            views = new FilteredElementCollector(doc).OfClass(typeof(View3D)).Cast<View3D>()
                .Where(ExportCandidates.ValidView).OrderBy(v => v.Name).ToArray();
            scope.DropDownStyle = ComboBoxStyle.DropDownList;
            scope.Dock = DockStyle.Fill;
            scope.Items.Add("Select a 3D coordination view (or explicitly choose full model)");
            scope.Items.Add("Full model (no view filtering; Revit links excluded)");
            foreach (var v in views) scope.Items.Add("Coordination view: " + v.Name);
            var saved = ExportPolicy.ReadPreference(LocalSettings.Root, package.HostIdentity, package.HostDocumentPath);
            // Prefer a previous successful federation on Update, then saved selection, then
            // an eligible active 3D view. Never silently default to full model from a sheet.
            if (update)
            {
                try
                {
                    var previous = FederationTransfer.Previous(package, false, true);
                    saved = new ExportPreference { Scope = previous.ExportScope,
                        ViewUniqueId = previous.ExportViewUniqueId, ExcludeCad = previous.ExcludeCad, IfcSetupKey = previous.HostIfcSetupKey };
                    package.SetCadPolicy(doc, saved.ExcludeCad);
                }
                catch (InvalidOperationException) { }
                catch (IOException) { }
            }
            scope.SelectedIndex = ExportPolicy.ScopeIndex(saved, (doc.ActiveView as View3D)?.UniqueId,
                views.Select(v => v.UniqueId).ToArray()) + 1;
            scope.Enabled = !nativeOnly;
            layout.Controls.Add(scope, 0, 1);
            setupList.DropDownStyle = ComboBoxStyle.DropDownList;
            setupList.Dock = DockStyle.Fill;
            setupList.Items.Add(nativeOnly ? "Native RVT-only exports use the connector's separate link policy" : "Choose the IFC export setup (same as File > Export > IFC)");
            if (!nativeOnly)
            {
                var setups = IfcSetup.Read(doc, out setupNotice);
                setupList.Items.AddRange(setups.Cast<object>().ToArray());
                setupList.SelectedIndex = IfcSetupPolicy.SelectionIndex(saved?.IfcSetupKey, setups.Select(x => x.Key)) + 1;
            }
            else setupList.SelectedIndex = 0;
            setupList.Enabled = !nativeOnly;
            layout.Controls.Add(setupList, 0, 2);
            cad.Text = "Exclude project-level CAD links and imports (DWG/DXF/SAT etc.) from new host/native RVT IFC exports. Embedded family CAD is not filtered.";
            cad.Checked = package.ExcludeCad;
            cad.Dock = DockStyle.Fill;
            layout.Controls.Add(cad, 0, 3);
            candidateSummary.Dock = DockStyle.Fill;
            candidateSummary.AutoEllipsis = true;
            layout.Controls.Add(candidateSummary, 0, 4);

            models.Dock = DockStyle.Fill;
            models.View = System.Windows.Forms.View.Details;
            models.FullRowSelect = true;
            models.MultiSelect = false;
            models.HideSelection = false;
            models.Columns.Add("Model", 225);
            models.Columns.Add("Action", 190);
            models.Columns.Add("IFC source / revision (UTC)", 550);
            layout.Controls.Add(models, 0, 5);

            choose.Text = "Select IFC source…";
            choose.AutoSize = true;
            choose.Anchor = AnchorStyles.Left;
            choose.Enabled = false;
            remember.Text = "Remember export settings";
            remember.AutoSize = true;
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false };
            actions.Controls.Add(choose);
            actions.Controls.Add(remember);
            layout.Controls.Add(actions, 0, 6);

            details.Multiline = true;
            details.ReadOnly = true;
            details.ScrollBars = ScrollBars.Both;
            details.WordWrap = false;
            details.Dock = DockStyle.Fill;
            layout.Controls.Add(details, 0, 7);
            status.Multiline = true;
            status.ReadOnly = true;
            status.ScrollBars = ScrollBars.Vertical;
            status.Dock = DockStyle.Fill;
            layout.Controls.Add(status, 0, 8);

            revision.Text = "I have verified that the selected IFCs represent the loaded link revisions (reload updated links first). "
                + "Matching GUIDs and file timestamps alone cannot certify revision parity.";
            revision.Dock = DockStyle.Fill;
            revision.AutoSize = false;
            revision.Visible = !inspectOnly && !diagnostic;
            layout.Controls.Add(revision, 0, 9);
            reuse.Text = "Reuse a verified unchanged full-model host IFC from this Revit session (if available).";
            reuse.Checked = !diagnostic;
            reuse.Visible = !inspectOnly && !nativeOnly;
            reuse.Dock = DockStyle.Fill;
            layout.Controls.Add(reuse, 0, 10);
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
            layout.Controls.Add(buttons, 0, 11);
            CancelButton = close;
            models.SelectedIndexChanged += (_, __) => ShowDetails();
            choose.Click += (_, __) => ChooseSource();
            scope.SelectedIndexChanged += (_, __) => { RefreshCandidates(); RefreshSetup(); ShowDetails(); RefreshStatus(); };
            setupList.SelectedIndexChanged += (_, __) => { RefreshSetup(); ShowDetails(); RefreshStatus(); };
            cad.CheckedChanged += (_, __) =>
            {
                try
                {
                    package.SetCadPolicy(document, cad.Checked);
                    policyError = null;
                }
                catch (Exception ex) { policyError = "CAD policy could not be applied: " + ex.Message; }
                revision.Checked = false;
                RefreshCandidates();
                RefreshSetup();
                RefreshRows(null);
            };
            remember.Click += (_, __) =>
            {
                try
                {
                    RecordSettings();
                    MessageBox.Show(this, SaveSettings() ? "Export settings remembered for this project." :
                        "Save the Revit project first to remember settings across sessions.", Text);
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            revision.CheckedChanged += (_, __) => RefreshStatus();
            proceed.Click += (_, __) => Accept();
            RefreshCandidates();
            RefreshSetup();
            RefreshRows(null);
        }

        private void RefreshSetup()
        {
            preparedSetup = null; setupError = null;
            if (nativeOnly) return;
            try
            {
                if (!HasScope || SelectedSetup == null) { package.ClearExportSetup(); return; }
                preparedSetup = SelectedSetup.Prepare(document, SelectedView);
                package.SetExportSetup(SelectedSetup, preparedSetup);
            }
            catch (Exception ex) { preparedSetup = null; package.ClearExportSetup(); setupError = ex.GetBaseException().Message; }
        }

        private void RefreshCandidates()
        {
            candidates = null; candidateError = null;
            if (nativeOnly)
            {
                candidateSummary.Text = "Native RVT-only operation; original IFCs are reused without filtering. No host export.";
                return;
            }
            if (!HasScope)
            {
                candidateSummary.Text = "Choose a coordination view first. No model or IFC export has started.";
                return;
            }
            try
            {
                string key = (SelectedView?.UniqueId ?? "(full)") + "|" + cad.Checked;
                if (!candidateCache.TryGetValue(key, out candidates))
                    candidateCache[key] = candidates = ExportCandidates.Inspect(document, SelectedView, cad.Checked);
                candidates.Validate();
                candidateSummary.Text = candidates.ModelCandidates.Length + " host model candidates | CAD links/imports: " +
                    candidates.CadLinks + "/" + candidates.CadImports + " (" + candidates.ExcludedCadIds.Length +
                    " excluded) | 2D annotations disabled. Select host row for category/workset counts.";
                if (policyError == null)
                {
                    package.SetScope(document, SelectedView);
                    package.RecordCandidates(candidates);
                }
            }
            catch (Exception ex)
            {
                candidateError = ex.Message;
                candidateSummary.Text = "Candidate inventory unavailable: " + ex.Message;
            }
        }

        private void RecordSettings()
        {
            if (!HasScope || candidates == null || candidateError != null || policyError != null)
                throw new InvalidOperationException(candidateError ?? policyError ?? "Choose a valid coordination view or full model first.");
            if (SelectedSetup == null || preparedSetup == null || setupError != null)
                throw new InvalidOperationException(setupError ?? "Choose a valid IFC export setup first.");
            package.SetScope(document, SelectedView);
            package.RecordCandidates(candidates);
            var fresh = SelectedSetup.Prepare(document, SelectedView);
            if (fresh.Fingerprint != preparedSetup.Fingerprint)
                throw new InvalidOperationException("IFC setup inputs changed. Reselect the setup before export.");
            package.SetExportSetup(SelectedSetup, fresh);
        }

        private bool SaveSettings() => ExportPolicy.SavePreference(LocalSettings.Root, package.HostIdentity, package.HostDocumentPath,
            new ExportPreference { Scope = SelectedView == null ? "Full model" : "Coordination view",
                ViewUniqueId = SelectedView?.UniqueId, ExcludeCad = cad.Checked, IfcSetupKey = SelectedSetup?.Key });

        private string HostDetails()
        {
            if (nativeOnly) return "Only native RVT exports are prepared; original IFCs are not filtered.";
            if (candidates == null) return candidateError ?? "Select an existing coordination view to count host candidates.";
            return (preparedSetup?.Description ?? setupError ?? setupNotice ?? "Choose an IFC export setup.") + "\r\n\r\n" +
                "Host candidates (collector estimate; not IFC entity counts): " + candidates.ModelCandidates.Length +
                "\r\nRevit links excluded: " + candidates.RvtLinks + "; project-level CAD excluded: " + candidates.ExcludedCadIds.Length +
                "\r\nDirect ID filter: " + (candidates.ExplicitIds == null ? "not required" : candidates.ExplicitIds.Length + " IDs") +
                "\r\nBy category:\r\n" + string.Join("\r\n", candidates.Categories.Select(c => c.Count + "  " + c.Name)) +
                "\r\n\r\nBy workset:\r\n" + string.Join("\r\n", candidates.Worksets.Select(c => c.Count + "  " + c.Name));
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
            if (selected == null && models.Items.Count != 0) models.Items[0].Selected = true;
            models.EndUpdate();
            ShowDetails();
            RefreshStatus();
        }

        private void ShowDetails()
        {
            var link = SelectedLink;
            choose.Enabled = link != null && link.Loaded && !link.Nested;
            details.Text = link == null ? HostDetails() :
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
            reuse.Enabled = HasScope && SelectedView == null && SelectedSetup?.IsLegacy == true;
            remember.Enabled = !nativeOnly && HasScope && candidates != null && candidateError == null && policyError == null && preparedSetup != null && setupError == null;
            bool temporary = SelectedView != null && SelectedView.IsTemporaryHideIsolateActive();
            bool needsRevision = package.Links.Any(l => l.Loaded && !l.Nested);
            int partial = package.Links.Count(l => l.Kind == "ifc" && l.MissingSourceControlGuids?.Length > 0);
            status.Text = (partial == 0 ? "" : partial + " source(s) have partial GUID matches; absent GUIDs are excluded from alignment. ") +
                (blockers.Length == 0 ? "Source paths ready. " : string.Join("\r\n", blockers) + "\r\n") +
                (nativeOnly ? "" : !HasScope ? "Choose a coordination view or explicitly choose full model." : SelectedView == null ? "Full-model host scope." : "Filtered host only; original IFC links remain complete. Hidden host geometry may be missing from clash results.") +
                (nativeOnly ? "" : "\r\n" + (setupError ?? (SelectedSetup == null ? setupNotice : preparedSetup == null ? "Choose an export scope." :
                    "IFC setup: " + SelectedSetup.Name + (SelectedSetup.IsLegacy ? " (legacy)" : " (native; no host cache).")))) +
                (candidateError == null ? "" : " " + candidateError) + (policyError == null ? "" : " " + policyError) +
                (temporary ? " Disable temporary hide/isolate; permanently hide elements instead." : "") +
                (nativeOnly ? " Only pending native RVT links will be exported. No host export." :
                    diagnostic ? " Diagnostic export is not a complete federation; nothing is sent." : "");
            proceed.Enabled = policyError == null && (nativeOnly ? package.Links.Any(l => l.Kind == "native-rvt-export") :
                HasScope && candidates != null && candidateError == null && preparedSetup != null && setupError == null && !temporary && (diagnostic || (blockers.Length == 0 && (!needsRevision || revision.Checked))));
        }

        private void Accept()
        {
            try
            {
                if (!diagnostic && package.TransferBlockers(true).Length != 0)
                    throw new InvalidOperationException("Resolve all loaded direct link sources before transferring.");
                if (!diagnostic && package.Links.Any(l => l.Loaded && !l.Nested) && !revision.Checked)
                    throw new InvalidOperationException("Verify the loaded link revisions first.");
                if (policyError != null) throw new InvalidOperationException(policyError);
                if (!nativeOnly)
                {
                    RecordSettings();
                    try { SaveSettings(); }
                    catch (IOException ex) { MessageBox.Show(this, "Settings used for this run but not remembered: " + ex.Message); }
                    catch (UnauthorizedAccessException ex) { MessageBox.Show(this, "Settings used for this run but not remembered: " + ex.Message); }
                }
                package.SourceRevisionsConfirmedByUser = revision.Checked;
                package.WriteManifest();
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Preflight", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }
}
