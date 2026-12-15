using System;
using System.IO;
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
            var panel = app.CreateRibbonPanel("Open BIM Suite");
            Add(panel, "PreparePackage", "Prepare\npackage", typeof(PrepareCommand),
                "Export the host and inventory the original IFC links without opening the viewer.");
            Add(panel, "SendPreview", "Send\npreview", typeof(SendCommand),
                "Open a local IFC federation preview in Open BIM Suite. Check coordinates before clash tests.");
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

        public Result OnShutdown(UIControlledApplication app) { return Result.Succeeded; }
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
            try
            {
                var document = data.Application.ActiveUIDocument?.Document;
                var package = CoordinationPackage.Create(document);
                TaskDialog.Show("Open BIM Suite", package.Summary() +
                    "\n\nPackage: " + package.DirectoryPath + "\nNo models have been sent.");
                return Result.Succeeded;
            }
            catch (Exception ex) { message = ex.Message; return Result.Failed; }
        }
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class SendCommand : IExternalCommand
    {
        private static int sending;
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            if (Interlocked.CompareExchange(ref sending, 1, 0) != 0)
            {
                TaskDialog.Show("Open BIM Suite", "A model transfer is already in progress.");
                return Result.Cancelled;
            }
            bool started = false;
            try
            {
                var executable = LocalSettings.Read();
                if (!File.Exists(executable)) executable = LocalSettings.Choose();
                if (executable == null) return Result.Cancelled;
                var package = CoordinationPackage.Create(data.Application.ActiveUIDocument?.Document);
                var blockers = package.TransferBlockers();
                if (blockers.Length != 0)
                {
                    TaskDialog.Show("Open BIM Suite", "Preview not sent:\n" + string.Join("\n", blockers)
                        + "\n\nInventory and host IFC: " + package.DirectoryPath);
                    return Result.Cancelled;
                }

                // Replacing a viewer session is explicit. Never silently discard another federation.
                var confirm = new TaskDialog("Open BIM Suite - federation preview")
                {
                    MainInstruction = "Replace the models currently open in Open BIM Suite?",
                    MainContent = package.Summary() +
                        "\n\nSave any existing viewer/issue work first. This preview loads source IFC coordinates, " +
                        "not Revit link-instance placements. Check at least three reference points against Revit " +
                        "before running any clash test. Reload updated IFC links in Revit first.\n\nNative RVT links and nested links are outside this preview.",
                    CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.Cancel,
                    DefaultButton = TaskDialogResult.Cancel
                };
                if (confirm.Show() != TaskDialogResult.Yes) return Result.Cancelled;

                // Only plain DTOs, file IO and MCP run on the worker. No Revit API off the command thread.
                var path = executable;
                Task.Run(() =>
                {
                    string outcome;
                    try
                    {
                        package.VerifySources();
                        using (var client = new SuiteMcpClient(path))
                            client.OpenFederation(package.ModelPaths());
                        outcome = "Open BIM Suite reported all expected filenames loaded. "
                            + "Placement is NOT verified. Review alignment before clash detection.";
                    }
                    catch (Exception ex)
                    {
                        outcome = "Transfer failed or could not be verified: " + ex.Message
                            + "\nOpen BIM Suite may contain a partially loaded federation.";
                    }
                    finally { Interlocked.Exchange(ref sending, 0); }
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
            finally { if (!started) Interlocked.Exchange(ref sending, 0); }
        }
    }
}
