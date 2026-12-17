using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace Bcfier.OpenBim.Revit2024
{
    public sealed class App : IExternalApplication
    {
        public Result OnStartup(UIControlledApplication app)
        {
            app.ControlledApplication.ProgressChanged += ExportProgress.OnProgress;
            app.ControlledApplication.DocumentChanged += HostExportCache.Changed;
            app.ControlledApplication.DocumentClosing += HostExportCache.Closing;
            var panel = app.CreateRibbonPanel("Open BIM Suite");
            Add(panel, "Preflight", "Model\npreflight", typeof(PreflightCommand),
                "Inspect link sources and revisions without starting IFC export or changing the viewer.");
            Add(panel, "ExportDiagnostics", "Export\ndiagnostics", typeof(ExportDiagnosticsCommand),
                "Isolate host geometry by Element ID, category, family/type or workset; local diagnostic export only.");
            Add(panel, "PrepareNativeLinks", "Prepare\nRVT links", typeof(PrepareNativeCommand),
                "Export only the loaded native RVT links separately; do not export the host or modify Suite.");
            Add(panel, "PreparePackage", "Prepare\npackage", typeof(PrepareCommand),
                "Inspect sources and export the host for diagnosis, without opening the viewer.");
            Add(panel, "SendPreview", "Send\npreview", typeof(SendCommand),
                "Open a local IFC federation preview in Open BIM Suite. Check coordinates before clash tests.");
            Add(panel, "UpdateModels", "Update\nmodels", typeof(UpdateCommand),
                "Replace changed models in the last aligned preview and recheck placement.");
            Add(panel, "OpenBcf", "Open\nissues", typeof(OpenBcfCommand),
                "Open an exported BCF file, choose an issue and navigate to matched GUIDs.");
            Add(panel, "PullBcf", "Pull\nissues", typeof(PullBcfCommand),
                "Export current Suite issues to a new local BCF 2.1 file.");
            Add(panel, "ConfigureMcp", "Settings", typeof(SettingsCommand),
                "Select the installed Open BIM Suite MCP executable.");
            return Result.Succeeded;
        }

        private static void Add(RibbonPanel panel, string name, string title, Type command, string tip)
        {
            var data = new PushButtonData("BcfierOpenBim_" + name, title,
                typeof(App).Assembly.Location, command.FullName);
            data.ToolTip = tip;
            panel.AddItem(data);
        }

        public Result OnShutdown(UIControlledApplication app)
        {
            app.ControlledApplication.ProgressChanged -= ExportProgress.OnProgress;
            app.ControlledApplication.DocumentChanged -= HostExportCache.Changed;
            app.ControlledApplication.DocumentClosing -= HostExportCache.Closing;
            HostExportCache.Clear();
            return Result.Succeeded;
        }
    }

    internal static class LocalSettings
    {
        internal static readonly string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BCFier", "OpenBimSuite");
        private static readonly string Config = Path.Combine(Root, "mcp-executable.txt");

        internal static string Read()
        {
            return File.Exists(Config) ? File.ReadAllText(Config).Trim() : null;
        }

        internal static string Choose()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "Select the installed Open BIM Suite MCP server";
                dialog.Filter = "Open BIM Suite MCP server (open-3d-viewer-mcp.exe)|open-3d-viewer-mcp.exe";
                dialog.CheckFileExists = true;
                var old = Read();
                if (File.Exists(old)) dialog.FileName = old;
                if (dialog.ShowDialog() != DialogResult.OK) return null;
                if (!string.Equals(Path.GetFileName(dialog.FileName), "open-3d-viewer-mcp.exe",
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Select the official MCP executable from your Open BIM Suite installation.");
                Directory.CreateDirectory(Root);
                File.WriteAllText(Config, dialog.FileName);
                return dialog.FileName;
            }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class SettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try { return LocalSettings.Choose() == null ? Result.Cancelled : Result.Succeeded; }
            catch (Exception ex) { message = ex.Message; return Result.Failed; }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class PrepareCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            if (!OperationGate.TryEnter()) return Result.Cancelled;
            try
            {
                var document = data.Application.ActiveUIDocument?.Document;
                var package = CoordinationPackage.Inspect(document);
                View3D view;
                bool reuse;
                using (var form = new PreflightForm(document, package, false, true, false))
                {
                    if (form.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                    view = form.SelectedView;
                    reuse = form.AllowHostReuse;
                }
                package.ExportHost(document, view, false, reuse);
                TaskDialog.Show("Open BIM Suite", package.Summary() +
                    "\n\nHost IFC: " + package.HostIfcPath +
                    "\nPackage: " + package.DirectoryPath + "\nDiagnostic only. No models have been sent.");
                return Result.Succeeded;
            }
            catch (Exception ex) { message = ex.Message; return Result.Failed; }
            finally { OperationGate.Exit(); }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class PreflightCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                var document = data.Application.ActiveUIDocument?.Document;
                var package = CoordinationPackage.Inspect(document);
                using (var form = new PreflightForm(document, package, true, false, false))
                    form.ShowDialog();
                TaskDialog.Show("Open BIM Suite", "Preflight inventory: " + package.DirectoryPath +
                    "\nNo IFC export or viewer operation was started.");
                return Result.Succeeded;
            }
            catch (Exception ex) { message = ex.Message; return Result.Failed; }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class PrepareNativeCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            if (!OperationGate.TryEnter()) return Result.Cancelled;
            try
            {
                var document = data.Application.ActiveUIDocument?.Document;
                var package = CoordinationPackage.Inspect(document);
                using (var form = new PreflightForm(document, package, false, true, false, true))
                {
                    if (form.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                }
                // Refuse ambiguous repeated instances before any native export. Other unresolved
                // original IFC sources need not be resolved for a diagnostic native-only export.
                if (package.TransferBlockers(true).Any(b => b.StartsWith("Repeated native RVT")))
                    throw new InvalidOperationException("Repeated native RVT instances not supported.");
                NativeRvtExport.Execute(document, package);
                TaskDialog.Show("Open BIM Suite", "Native RVT link export finished. No host export or viewer operation.\n" +
                    package.DirectoryPath);
                return Result.Succeeded;
            }
            catch (Exception ex) { message = ex.Message; return Result.Failed; }
            finally { OperationGate.Exit(); }
        }
    }

    internal static class OperationGate
    {
        private static int active;
        internal static bool TryEnter() => Interlocked.CompareExchange(ref active, 1, 0) == 0;
        internal static void Exit() => Interlocked.Exchange(ref active, 0);
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class SendCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return Run(data, ref message, false);
        }

        internal static Result Run(ExternalCommandData data, ref string message, bool update)
        {
            if (!OperationGate.TryEnter())
            {
                TaskDialog.Show("Open BIM Suite", "A model transfer is already in progress.");
                return Result.Cancelled;
            }
            bool started = false;
            try
            {
                var document = data.Application.ActiveUIDocument?.Document;
                var package = CoordinationPackage.Inspect(document);
                View3D view;
                bool reuse;
                using (var form = new PreflightForm(document, package, false, false, update))
                {
                    if (form.ShowDialog() != DialogResult.OK) return Result.Cancelled;
                    view = form.SelectedView;
                    reuse = form.AllowHostReuse;
                }
                var blockers = package.TransferBlockers(true);
                if (blockers.Length != 0)
                    throw new InvalidOperationException("Preview blocked before export:\n" + string.Join("\n", blockers));
                if (update) FederationTransfer.Previous(package, true, true);
                var executable = LocalSettings.Read();
                if (!File.Exists(executable)) executable = LocalSettings.Choose();
                if (executable == null) return Result.Cancelled;
                // Replacing a viewer session is explicit. Never silently discard another federation.
                var confirm = new TaskDialog("Open BIM Suite - federation preview")
                {
                    MainInstruction = update ? "Update the previous coordination federation?" : "Replace the models currently open in Open BIM Suite?",
                    MainContent = package.Summary() +
                        "\n\nSave any existing viewer/issue work first. We attempt to align against spatially distributed matching IFC GUIDs. " +
                        "If the fit fails, review the partial preview and alignment log; do not run clashes. Inspect control points manually " +
                        "before relying on results. Reload updated IFC links in Revit first. Nested/unloaded links are excluded. " +
                        "Filtered exports omit hidden host geometry; linked IFCs are reused in full. " +
                        (reuse ? "A verified unchanged full-model host IFC may be reused." : "A fresh host IFC export is requested."),
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.Cancel,
                    DefaultButton = TaskDialogResult.Cancel
                };
                if (confirm.Show() != TaskDialogResult.Yes) return Result.Cancelled;

                // Verify all source bytes before paying the cost of the host export.
                package.VerifyLinkSources(true);
                // Each pending native link exports under Autodesk's linked-document scope before
                // the potentially expensive host export; no IFC link is re-exported.
                NativeRvtExport.Execute(document, package);
                blockers = package.TransferBlockers();
                if (blockers.Length != 0)
                    throw new InvalidOperationException("Transfer blocked after native link export:\n" + string.Join("\n", blockers));
                if (update) FederationTransfer.Previous(package);
                package.ExportHost(document, view, true, reuse);
                package.VerifyLinkSources(false);
                // Only plain DTOs, file IO and MCP run on the worker. No Revit API off the command thread.
                var path = executable;
                Task.Run(() =>
                {
                    string outcome;
                    try
                    {
                        outcome = FederationTransfer.Run(path, package, update);
                    }
                    catch (Exception ex)
                    {
                        outcome = "Transfer failed or could not be verified: " + ex.Message
                            + "\nOpen BIM Suite may contain a partially loaded federation.";
                    }
                    finally { OperationGate.Exit(); }
                    try
                    {
                        File.WriteAllText(Path.Combine(package.DirectoryPath, "transfer-result.txt"), outcome);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                    MessageBox.Show(outcome + "\n\nPackage: " + package.DirectoryPath,
                        "Open BIM Suite", MessageBoxButtons.OK, MessageBoxIcon.Information);
                });
                started = true;
                return Result.Succeeded;
            }
            catch (Exception ex) { message = ex.Message; return Result.Failed; }
            finally { if (!started) OperationGate.Exit(); }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class UpdateCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        { return SendCommand.Run(data, ref message, true); }
    }
}
