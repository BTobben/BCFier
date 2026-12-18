using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;

namespace Bcfier.OpenBim.Revit2024
{
    public sealed partial class CoordinationPackage
    {
        internal static CoordinationPackage Inspect(Document doc)
        {
            if (doc == null || doc.IsFamilyDocument || doc.IsLinked || doc.IsReadOnly || doc.IsModifiable)
                throw new InvalidOperationException("Open an editable Revit project, outside an active transaction.");
            if (doc.Application.VersionNumber != "2024")
                throw new InvalidOperationException("This connector targets Revit 2024 only.");

            var preflightTimer = System.Diagnostics.Stopwatch.StartNew();
            var package = new CoordinationPackage
            {
                Schema = "bcfier.openbim.coordination-preview/5",
                CreatedUtc = DateTime.UtcNow.ToString("o"),
                RevitVersion = doc.Application.VersionNumber,
                HostTitle = doc.Title,
                HostIdentity = doc.ProjectInformation.UniqueId,
                HostDocumentPath = doc.PathName,
                HostCoordinateBase = "Not selected",
                ExportScope = "Not selected",
                ExportStatus = "Preflight started; no export",
                IfcAssemblies = LoadedIfcAssemblies(),
                Links = new List<LinkRecord>()
            };
            package.ExcludeCad = ExportPolicy.ReadPreference(LocalSettings.Root, package.HostIdentity, package.HostDocumentPath)?.ExcludeCad ?? true;
            var position = doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero);
            package.HostSharedOriginMm = new[] { Mm(position.EastWest), Mm(position.NorthSouth), Mm(position.Elevation) };
            package.HostProjectPositionAngleRadians = position.Angle;
            package.DirectoryPath = Path.Combine(LocalSettings.Root, "Packages",
                DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(package.DirectoryPath);
            package.WriteManifest();
            try
            {
                package.Links = Inventory(doc, package);
                package.PreflightMilliseconds = preflightTimer.ElapsedMilliseconds;
                package.ExportStatus = "Preflight completed; no export";
                package.WriteManifest();
                return package;
            }
            catch (Exception ex)
            {
                package.PreflightMilliseconds = preflightTimer.ElapsedMilliseconds;
                package.ExportStatus = "Preflight failed: " + ex.Message;
                package.WriteManifest();
                throw new InvalidOperationException(ex.Message + "\nInventory: " + package.DirectoryPath, ex);
            }
        }

        internal void SetScope(Document doc, View3D view)
        {
            if (view != null && !ExportCandidates.ValidView(view))
                throw new InvalidOperationException("Choose a non-perspective 3D view without temporary hide/isolate; use permanent visibility settings.");
            ExportScope = view == null ? "Full model" : "Coordination view";
            ExportViewUniqueId = view?.UniqueId;
            ExportViewName = view?.Name;
            // Full model uses a deterministic last phase, not the incidental active sheet.
            var phase = view == null ? doc.Phases.Cast<Phase>().LastOrDefault()?.Id : view.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId();
            HostActiveViewPhaseId = phase?.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            WriteManifest();
        }

        internal void RecordCandidates(ExportCandidates candidates)
        {
            HostCandidateCount = candidates.ModelCandidates.Length;
            HostCadImportCount = candidates.CadImports;
            HostCadLinkCount = candidates.CadLinks;
            HostExcludedCadIds = candidates.ExcludedCadIds;
            HostCategoryCounts = candidates.Categories;
            HostWorksetCounts = candidates.Worksets;
            HostDirectIdOption = candidates.ExplicitIds == null ? null : ExportPolicy.IdOption(candidates.ExplicitIds).Key;
            candidates.Write(DirectoryPath, "host");
            WriteManifest();
        }

        internal void SetCadPolicy(Document doc, bool excludeCad)
        {
            if (ExcludeCad == excludeCad) return;
            ExcludeCad = excludeCad;
            // Replan automatic native exports/cached native IFCs for the new policy. Existing
            // original IFCs and explicitly selected external IFCs are never altered.
            foreach (var link in Links.Where(l => l.Loaded && !l.Nested && l.OriginalKind == "native-rvt" &&
                (l.Kind != "ifc" || l.NativeExportState == "Reuse cached native IFC")))
            {
                var instance = doc.GetElement(link.InstanceUniqueId) as RevitLinkInstance;
                var loaded = instance?.GetLinkDocument();
                if (loaded == null) throw new InvalidOperationException("Native RVT link is no longer loaded: " + link.InstanceName);
                link.Controls = RevitElements.Sample(loaded, instance.GetTotalTransform(), true, null, excludeCad);
                NativeRvtExport.Plan(doc, loaded, link, excludeCad);
            }
            WriteManifest();
        }

        private PreparedIfcSetup hostSetup;

        internal void SetExportSetup(IfcSetup setup, PreparedIfcSetup prepared)
        {
            if (setup == null || prepared == null || prepared.Setup != setup)
                throw new InvalidOperationException("Choose a valid IFC export setup.");
            hostSetup = prepared;
            HostIfcSetupKey = setup.Key;
            HostIfcSetupName = setup.Name;
            HostIfcSetupFingerprint = prepared.Fingerprint;
            HostIfcSetupDescription = prepared.Description;
            HostActiveViewPhaseId = prepared.Phase;
            HostCoordinateBase = prepared.CoordinateBase;
            prepared.Write(DirectoryPath);
            WriteManifest();
        }

        internal void ClearExportSetup()
        {
            hostSetup = null;
            HostIfcSetupKey = HostIfcSetupName = HostIfcSetupFingerprint = HostIfcSetupDescription = null;
            HostCoordinateBase = "Not selected";
            foreach (var name in new[] { "ifc-setup.txt", "ifc-setup-original.json", "ifc-setup-effective.json" })
            {
                var file = Path.Combine(DirectoryPath, name);
                if (File.Exists(file)) File.Delete(file);
            }
            WriteManifest();
        }

        internal void ExportHost(Document doc, View3D view, bool requireControls = false, bool allowReuse = false)
        {
            if (hostSetup == null) throw new InvalidOperationException("No IFC export setup selected.");
            var prepared = hostSetup;
            prepared.Validate(doc, view);
            if (HostIfcSetupFingerprint != prepared.Fingerprint)
                throw new InvalidOperationException("Confirmed IFC setup differs from the preflight manifest. Run preflight again.");
            SetScope(doc, view);
            SetExportSetup(prepared.Setup, prepared);
            allowReuse = allowReuse && prepared.Setup.IsLegacy;
            var name = "host-" + Guid.NewGuid().ToString("N") + ".ifc";
            var target = Path.Combine(DirectoryPath, name);
            var timer = System.Diagnostics.Stopwatch.StartNew();
            ExportStatus = "Collecting host controls (no IFC export yet)";
            WriteManifest();
            try
            {
                var candidates = ExportCandidates.Inspect(doc, view, ExcludeCad);
                candidates.Validate();
                RecordCandidates(candidates);
                // Host-only diagnostics need no geometric control sampling.
                HostControls = requireControls ? RevitElements.Sample(doc, Transform.Identity, true, view, ExcludeCad) :
                    new List<ControlElement>();
                if (requireControls)
                {
                    if (HostControls.Count < 4)
                        throw new InvalidOperationException("The selected host scope has fewer than four candidate control GUIDs. Choose a larger 3D coordination view or use Prepare package for a host-only diagnostic.");
                    RigidPlacement.Fit(HostControls.Select(c => new PointPair { From = c.HostCenterMetres, To = c.HostCenterMetres }).ToList());
                }
                string key = HostExportCache.Fingerprint(doc, this, view);
                string cachedHash;
                if (allowReuse && HostExportCache.TryCopy(doc, key, target, out cachedHash))
                {
                    HostIfcPath = target;
                    HostSha256 = cachedHash;
                    HostExportReused = true;
                    HostExportCacheStatus = "Reused unchanged verified full-model host IFC (same Revit session)";
                    ExportStatus = HostExportCacheStatus;
                    return;
                }
                if (view == null) HostExportCache.Clear();
                HostExportCacheStatus = !prepared.Setup.IsLegacy ? "Native IFC setup exports are not cached" : view != null ? "Filtered host exports are never cached" :
                    key == null ? "Unknown/modified host or linked document state; fresh export" :
                    allowReuse ? "No verified matching cache; fresh export" : "Fresh export requested";
                ExportStatus = "Host IFC export started: " + target;
                IfcAssemblies = LoadedIfcAssemblies();
                WriteManifest();
                using (var options = prepared.Options(doc, view, candidates.ExplicitIds))
                {
                    using (var transaction = new Transaction(doc, "Open BIM Suite - temporary IFC export"))
                    {
                        if (transaction.Start() != TransactionStatus.Started)
                            throw new InvalidOperationException("Could not start IFC export transaction.");
                        bool exported;
                        try
                        {
                            using (var progress = ExportProgress.Begin(Path.Combine(DirectoryPath, "export-progress.log"), "host IFC"))
                            { exported = doc.Export(DirectoryPath, name, options); progress.Completed(exported); }
                        }
                        finally
                        {
                            if (transaction.RollBack() != TransactionStatus.RolledBack)
                                throw new InvalidOperationException("Temporary IFC export transaction did not roll back.");
                        }
                        if (!exported || !File.Exists(target) || new FileInfo(target).Length == 0)
                            throw new IOException("Revit did not produce the host IFC.");
                    }
                }
                ExportCandidates.CheckExcludedCad(doc, target, candidates.ExcludedCadIds, Path.Combine(DirectoryPath, "host-cad-check.txt"));
                HostIfcPath = target;
                // Recheck the post-export state; IFC assemblies can load during first export.
                // Only a full-model export returning successfully with a rolled-back transaction is eligible.
                if (view == null && HostExportCache.Register(doc, HostExportCache.Fingerprint(doc, this, view), target))
                    HostExportCacheStatus += "; cached for this unchanged Revit session";
                ExportStatus = "Host IFC export completed in " + timer.Elapsed.TotalSeconds.ToString("F1",
                    System.Globalization.CultureInfo.InvariantCulture) + " seconds";
            }
            catch (Exception ex)
            {
                ExportStatus = "Host export failed: " + ex.Message;
                throw new InvalidOperationException(ex.Message + "\nInventory: " + DirectoryPath, ex);
            }
            finally
            {
                IfcAssemblies = LoadedIfcAssemblies();
                WriteManifest();
            }
        }

        internal static IFCExportOptions LegacyHostOptions(View3D view, string phase, long[] directIds = null)
        {
            var options = new IFCExportOptions();
            options.FileVersion = IFCVersion.IFC4RV;
            options.FilterViewId = view == null ? ElementId.InvalidElementId : view.Id;
            options.AddOption("SitePlacement", "Shared");
            options.AddOption("ExportingLinks", "DontExport");
            options.AddOption("ExportLinkedFiles", "DontExport");
            options.AddOption("VisibleElementsOfCurrentView", view == null ? "false" : "true");
            options.AddOption("StoreIFCGUID", "false");
            options.AddOption("Export2DElements", "false");
            options.AddOption("ExportIFCCommonPropertySets", "true");
            if (!string.IsNullOrEmpty(phase) && phase != "-1") options.AddOption("ActivePhaseId", phase);
            ExportCandidates.ApplyIds(options, directIds);
            return options;
        }

        private static string[] LoadedIfcAssemblies() =>
            AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.IndexOf("IFC", StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(a => a.FullName).OrderBy(n => n).ToArray();

        private static List<LinkRecord> Inventory(Document doc, CoordinationPackage package)
        {
            var result = new List<LinkRecord>();
            foreach (var instance in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance))
                .Cast<RevitLinkInstance>())
            {
                var linkTimer = System.Diagnostics.Stopwatch.StartNew();
                var type = doc.GetElement(instance.GetTypeId()) as RevitLinkType;
                var loaded = instance.GetLinkDocument();
                var warnings = new List<string>();
                var hints = ReferenceHints(type, loaded, warnings);
                var transform = instance.GetTotalTransform();
                var record = new LinkRecord
                {
                    InstanceUniqueId = instance.UniqueId,
                    InstanceName = instance.Name,
                    TypeName = type?.Name,
                    Loaded = loaded != null,
                    NativeDocumentKnown = loaded != null && loaded.IsModelInCloud,
                    Nested = type != null && type.IsNestedLink,
                    OriginMm = new[] { Mm(transform.Origin.X), Mm(transform.Origin.Y), Mm(transform.Origin.Z) },
                    BasisX = Vector(transform.BasisX),
                    BasisY = Vector(transform.BasisY),
                    BasisZ = Vector(transform.BasisZ),
                    PathHints = hints,
                    ReferenceWarnings = warnings.ToArray(),
                    Kind = "unresolved"
                };
                record.OriginalKind = IfcLinkSources.Classify(record);
                var sampleTimer = System.Diagnostics.Stopwatch.StartNew();
                if (record.Loaded && !record.Nested)
                    record.Controls = RevitElements.Sample(loaded, transform, record.OriginalKind == "native-rvt", null,
                        package.ExcludeCad && record.OriginalKind == "native-rvt");
                record.SampleMilliseconds = sampleTimer.ElapsedMilliseconds;
                var sourceTimer = System.Diagnostics.Stopwatch.StartNew();
                IfcLinkSources.Resolve(doc.PathName, record);
                if (record.OriginalKind == "native-rvt")
                    NativeRvtExport.Plan(doc, loaded, record, package.ExcludeCad);
                if (record.Loaded && !record.Nested && record.Kind != "ifc" && record.Kind != "native-rvt-export" && !record.SourceCandidateNeedsReview)
                {
                    var remembered = SourceMappings.Read(package, record);
                    if (remembered != null)
                        IfcLinkSources.Assign(doc.PathName, record, remembered, "Remembered manual source", true);
                }
                record.SourceCheckMilliseconds = sourceTimer.ElapsedMilliseconds;
                record.LinkPreflightMilliseconds = linkTimer.ElapsedMilliseconds;
                result.Add(record);
                package.Links = result;
                package.WriteManifest();
            }
            return result.OrderBy(x => x.InstanceName).ThenBy(x => x.InstanceUniqueId).ToList();
        }

        internal static string[] ReferenceHints(RevitLinkType type, Document loaded, List<string> warnings)
        {
            var hints = new List<string>();
            if (type != null)
            {
                try
                {
                    foreach (var reference in type.GetExternalResourceReferences().Values)
                    {
                        hints.Add(reference.InSessionPath);
                        foreach (var value in reference.GetReferenceInformation().Values)
                            if (IfcLinkSources.IsIfc(value) || IfcLinkSources.IsCache(value)) hints.Add(value);
                    }
                }
                catch (Exception ex) { warnings.Add("Resource reference: " + ex.Message); }
                try
                {
                    if (type.IsExternalFileReference())
                    {
                        var file = type.GetExternalFileReference();
                        hints.Add(ModelPathUtils.ConvertModelPathToUserVisiblePath(file.GetAbsolutePath()));
                        hints.Add(ModelPathUtils.ConvertModelPathToUserVisiblePath(file.GetPath()));
                    }
                }
                catch (Exception ex) { warnings.Add("File reference: " + ex.Message); }
            }
            if (loaded != null)
            {
                hints.Add(loaded.PathName);
                try
                {
                    // Autodesk's own IFC exporter reads this provenance parameter on linked caches.
                    var original = loaded.ProjectInformation?.LookupParameter("Original IFC File Name");
                    if (original != null && original.StorageType == StorageType.String)
                        hints.Add(original.AsString());
                }
                catch (Exception ex) { warnings.Add("Original IFC file reference: " + ex.Message); }
            }
            return hints.Where(h => !string.IsNullOrWhiteSpace(h)).Distinct().ToArray();
        }

        private static double Mm(double feet) { return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters); }
        private static double[] Vector(XYZ xyz) { return new[] { xyz.X, xyz.Y, xyz.Z }; }
    }
}
