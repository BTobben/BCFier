using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;

namespace Bcfier.OpenBim.Revit2024
{
    public sealed partial class CoordinationPackage
    {
        public static CoordinationPackage Create(Document doc)
        {
            if (doc == null || doc.IsFamilyDocument || doc.IsLinked || doc.IsReadOnly || doc.IsModifiable)
                throw new InvalidOperationException("Open an editable Revit project, outside an active transaction.");
            if (doc.Application.VersionNumber != "2024")
                throw new InvalidOperationException("This connector targets Revit 2024 only.");

            var package = new CoordinationPackage
            {
                Schema = "bcfier.openbim.coordination-preview/2",
                CreatedUtc = DateTime.UtcNow.ToString("o"),
                RevitVersion = doc.Application.VersionNumber,
                HostTitle = doc.Title,
                HostIdentity = doc.ProjectInformation.UniqueId,
                HostDocumentPath = doc.PathName,
                HostControls = RevitElements.Sample(doc, Transform.Identity, true),
                HostCoordinateBase = "Shared",
                Links = Inventory(doc)
            };
            var position = doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero);
            package.HostSharedOriginMm = new[] { Mm(position.EastWest), Mm(position.NorthSouth), Mm(position.Elevation) };
            package.HostProjectPositionAngleRadians = position.Angle;
            var phase = doc.ActiveView?.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId();
            package.HostActiveViewPhaseId = phase?.Value.ToString();

            package.DirectoryPath = Path.Combine(LocalSettings.Root, "Packages",
                DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(package.DirectoryPath);
            // Preserve a diagnostic inventory even if export fails.
            package.WriteManifest();
            var name = "host-" + Guid.NewGuid().ToString("N") + ".ifc";
            var target = Path.Combine(package.DirectoryPath, name);
            using (var options = new IFCExportOptions())
            {
                options.FileVersion = IFCVersion.IFC4RV;
                // The host is exported once, without embedding its linked models.
                options.FilterViewId = ElementId.InvalidElementId;
                options.AddOption("SitePlacement", "Shared");
                options.AddOption("ExportLinkedFiles", "DontExport");
                options.AddOption("VisibleElementsOfCurrentView", "false");
                options.AddOption("StoreIFCGUID", "false");
                options.AddOption("ExportIFCCommonPropertySets", "true");
                if (phase != null && phase != ElementId.InvalidElementId)
                    options.AddOption("ActivePhaseId", phase.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));

                using (var transaction = new Transaction(doc, "Open BIM Suite - temporary IFC export"))
                {
                    if (transaction.Start() != TransactionStatus.Started)
                        throw new InvalidOperationException("Could not start IFC export transaction.");
                    bool exported;
                    try { exported = doc.Export(package.DirectoryPath, name, options); }
                    finally
                    {
                        if (transaction.RollBack() != TransactionStatus.RolledBack)
                            throw new InvalidOperationException("Temporary IFC export transaction did not roll back.");
                    }
                    if (!exported || !File.Exists(target) || new FileInfo(target).Length == 0)
                        throw new IOException("Revit did not produce the host IFC. Inventory: " + package.DirectoryPath);
                }
            }

            package.HostIfcPath = target;
            package.WriteManifest();
            return package;
        }

        private static List<LinkRecord> Inventory(Document doc)
        {
            var result = new List<LinkRecord>();
            foreach (var instance in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>())
            {
                var type = doc.GetElement(instance.GetTypeId()) as RevitLinkType;
                var loaded = instance.GetLinkDocument();
                var hints = new List<string>();
                var warnings = new List<string>();
                if (type != null)
                {
                    try
                    {
                        foreach (var reference in type.GetExternalResourceReferences().Values)
                        {
                            hints.Add(reference.InSessionPath);
                            foreach (var value in reference.GetReferenceInformation().Values)
                                if (IsIfc(value) || IsIfcCache(value)) hints.Add(value);
                        }
                    }
                    catch (Exception ex) { warnings.Add("Resource reference: " + ex.Message); }
                    try
                    {
                        if (type.IsExternalFileReference())
                            hints.Add(ModelPathUtils.ConvertModelPathToUserVisiblePath(
                                type.GetExternalFileReference().GetAbsolutePath()));
                    }
                    catch (Exception ex) { warnings.Add("File reference: " + ex.Message); }
                }
                if (loaded != null) hints.Add(loaded.PathName);
                var transform = instance.GetTotalTransform();
                var record = new LinkRecord
                {
                    InstanceUniqueId = instance.UniqueId,
                    InstanceName = instance.Name,
                    TypeName = type?.Name,
                    Loaded = loaded != null,
                    Nested = type != null && type.IsNestedLink,
                    OriginMm = new[] { Mm(transform.Origin.X), Mm(transform.Origin.Y), Mm(transform.Origin.Z) },
                    BasisX = Vector(transform.BasisX),
                    BasisY = Vector(transform.BasisY),
                    BasisZ = Vector(transform.BasisZ),
                    PathHints = hints.Where(h => !string.IsNullOrWhiteSpace(h)).Distinct().ToArray(),
                    ReferenceWarnings = warnings.ToArray(),
                    Kind = "unresolved"
                };
                ResolveSource(doc.PathName, record);
                if (record.Loaded && !record.Nested && record.Kind == "ifc")
                    record.Controls = RevitElements.Sample(loaded, transform, false);
                result.Add(record);
            }
            return result.OrderBy(x => x.InstanceName).ThenBy(x => x.InstanceUniqueId).ToList();
        }

        private static double Mm(double feet) { return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters); }
        private static double[] Vector(XYZ xyz) { return new[] { xyz.X, xyz.Y, xyz.Z }; }
        private static bool IsIfc(string path)
        {
            return !string.IsNullOrWhiteSpace(path) &&
                (path.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith(".ifczip", StringComparison.OrdinalIgnoreCase));
        }
        private static bool IsIfcCache(string path)
        {
            return !string.IsNullOrWhiteSpace(path) &&
                (path.EndsWith(".ifc.rvt", StringComparison.OrdinalIgnoreCase) ||
                 path.EndsWith(".ifczip.rvt", StringComparison.OrdinalIgnoreCase));
        }
        private static string LocalPath(string host, string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path)) return null;
                // Do not turn cloud/server display paths into guessed local filenames.
                if (path.Contains("://")) return null;
                if (!Path.IsPathRooted(path))
                {
                    if (string.IsNullOrWhiteSpace(host) || host.Contains("://") || !Path.IsPathRooted(host))
                        return null;
                    path = Path.Combine(Path.GetDirectoryName(host), path);
                }
                var full = Path.GetFullPath(path);
                return File.Exists(full) ? full : null;
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static void ResolveSource(string host, LinkRecord link)
        {
            var hints = link.PathHints;
            var explicitPaths = hints.Where(IsIfc).Select(h => LocalPath(host, h))
                .Where(h => h != null).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            // The cache name is deliberately not accepted as proof of the original IFC source.
            // If Revit only exposes a cache, retain the path hint for manual diagnosis.
            if (explicitPaths.Length == 1)
            {
                link.Kind = "ifc";
                link.SourcePath = explicitPaths[0];
                link.SourceResolution = "explicit IFC reference";
                var info = new FileInfo(link.SourcePath);
                link.SourceBytes = info.Length;
                link.SourceLastWriteUtc = info.LastWriteTimeUtc.ToString("o");
                return;
            }
            if (explicitPaths.Length > 1)
                link.SourceResolution = "ambiguous IFC references";
            else if (hints.Any(h => IsIfc(h) || IsIfcCache(h)) || IsIfcCache(link.TypeName) || IsIfc(link.TypeName))
                link.SourceResolution = "IFC source not confirmed or unavailable; do not use generated Revit cache";
            else if (hints.Any(h => h.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)))
            {
                link.Kind = "native-rvt";
                link.SourceResolution = "excluded from IFC-only preview";
            }
            else link.SourceResolution = "unresolved reference";
        }

    }
}
