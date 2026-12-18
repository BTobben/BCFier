using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Bcfier.OpenBim.Revit2024
{
    public sealed class ControlElement
    {
        public string Guid { get; set; }
        public string UniqueId { get; set; }
        public double[] HostCenterMetres { get; set; }
        public string CategoryName { get; set; }
        public string ElementClass { get; set; }
        public bool DatumLike { get; set; }
    }

    // Serialization format is our own diagnostic manifest, not an Open BIM Suite project file.
    public sealed class LinkRecord
    {
        public string InstanceUniqueId { get; set; }
        public string InstanceName { get; set; }
        public string TypeName { get; set; }
        public bool Loaded { get; set; }
        public bool Nested { get; set; }
        public string Kind { get; set; }
        public string OriginalKind { get; set; }
        public bool NativeDocumentKnown { get; set; }
        public string NativeModelIdentity { get; set; }
        public string NativeRevision { get; set; }
        public string NativeCacheKey { get; set; }
        public string NativeExportPhase { get; set; }
        public string NativeExportState { get; set; }
        public bool NativeExcludeCad { get; set; }
        public int NativeExcludedCadCount { get; set; }
        public string CachePath { get; set; }
        public string CacheLastWriteUtc { get; set; }
        public int ConfirmedSourceControls { get; set; }
        public int SourceSampleCount { get; set; }
        public long SampleMilliseconds { get; set; }
        public long SourceCheckMilliseconds { get; set; }
        public long LinkPreflightMilliseconds { get; set; }
        public bool SourceScanMemoized { get; set; }
        public string[] MissingSourceControlGuids { get; set; }
        public string SourceError { get; set; }
        public bool SourceCandidateNeedsReview { get; set; }
        public string SourcePath { get; set; }
        public string SourceResolution { get; set; }
        public string[] PathHints { get; set; }
        public string[] ReferenceWarnings { get; set; }
        public List<ControlElement> Controls { get; set; }
        public string Sha256 { get; set; }
        public long? SourceBytes { get; set; }
        public string SourceLastWriteUtc { get; set; }
        public double[] OriginMm { get; set; }
        public double[] BasisX { get; set; }
        public double[] BasisY { get; set; }
        public double[] BasisZ { get; set; }
    }

    public sealed partial class CoordinationPackage
    {
        public string Schema { get; set; }
        public string CreatedUtc { get; set; }
        public string RevitVersion { get; set; }
        public string HostTitle { get; set; }
        public string HostIdentity { get; set; }
        public string HostDocumentPath { get; set; }
        public List<ControlElement> HostControls { get; set; }
        public string HostSha256 { get; set; }
        public string HostIfcPath { get; set; }
        public bool HostExportReused { get; set; }
        public string HostExportCacheStatus { get; set; }
        public string DirectoryPath { get; set; }
        public string HostCoordinateBase { get; set; }
        public double[] HostSharedOriginMm { get; set; }
        public double HostProjectPositionAngleRadians { get; set; }
        public string HostActiveViewPhaseId { get; set; }
        public string HostIfcSetupKey { get; set; }
        public string HostIfcSetupName { get; set; }
        public string HostIfcSetupFingerprint { get; set; }
        public string HostIfcSetupDescription { get; set; }
        public List<LinkRecord> Links { get; set; }
        public string ExportScope { get; set; }
        public bool ExcludeCad { get; set; } = true;
        public int HostCandidateCount { get; set; }
        public int HostCadLinkCount { get; set; }
        public int HostCadImportCount { get; set; }
        public long[] HostExcludedCadIds { get; set; }
        public CandidateCount[] HostCategoryCounts { get; set; }
        public CandidateCount[] HostWorksetCounts { get; set; }
        public string HostDirectIdOption { get; set; }
        public string ExportViewUniqueId { get; set; }
        public string ExportViewName { get; set; }
        public bool SourceRevisionsConfirmedByUser { get; set; }
        public string ExportStatus { get; set; }
        public long PreflightMilliseconds { get; set; }
        public string[] IfcAssemblies { get; set; }

        internal void WriteManifest()
        {
            File.WriteAllText(Path.Combine(DirectoryPath, "coordination-manifest.json"),
                Json.Create().Serialize(this));
        }

        public string[] ModelPaths()
        {
            return new[] { HostIfcPath }.Concat(Links.Where(l => l.Loaded && !l.Nested && l.Kind == "ifc")
                .Select(l => l.SourcePath)).ToArray();
        }

        public string[] TransferBlockers(bool allowPlannedNative = false)
        {
            var loaded = Links.Where(l => l.Loaded && !l.Nested).ToArray();
            var errors = loaded.Where(l => !(allowPlannedNative && l.Kind == "native-rvt-export") &&
                (l.Kind != "ifc" || string.IsNullOrEmpty(l.SourcePath)))
                .Select(l => "Unresolved link: " + l.InstanceName + " — " + l.SourceResolution).ToList();
            // Revit can place the same IFC more than once. Sending a source once would lose instances.
            foreach (var duplicate in ModelPaths().Where(p => !string.IsNullOrEmpty(p)).GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1))
                errors.Add("Repeated IFC instance or duplicate basename: " + duplicate.Key);
            foreach (var duplicate in loaded.Where(l => !string.IsNullOrEmpty(l.NativeModelIdentity))
                .GroupBy(l => l.NativeModelIdentity, StringComparer.Ordinal).Where(g => g.Count() > 1))
                errors.Add("Repeated native RVT instances are not supported: " + duplicate.First().InstanceName);
            return errors.ToArray();
        }

        public void VerifySources()
        {
            if (!File.Exists(HostIfcPath) || new FileInfo(HostIfcPath).Length == 0)
                throw new IOException("Host IFC missing.");
            VerifyLinkSources(false);
        }

        internal void VerifyLinkSources(bool checkDigest)
        {
            foreach (var link in Links.Where(l => l.Loaded && !l.Nested && l.Kind == "ifc"))
            {
                var current = new FileInfo(link.SourcePath);
                if (!current.Exists || current.Length != link.SourceBytes ||
                    current.LastWriteTimeUtc.ToString("o") != link.SourceLastWriteUtc)
                    throw new IOException("IFC changed since inventory: " + Path.GetFileName(link.SourcePath));
                if (checkDigest && !string.IsNullOrEmpty(link.Sha256) && IfcLinkSources.Digest(link.SourcePath) != link.Sha256)
                    throw new IOException("IFC content changed since preflight: " + Path.GetFileName(link.SourcePath));
            }
        }

        public string Summary()
        {
            return "Host: " + HostTitle + "\nExport scope: " + ExportScope +
                (ExportViewName == null ? "" : " — " + ExportViewName) +
                "\nIFC setup: " + (HostIfcSetupName ?? "(not selected)") + "\nCoordinate basis: " + HostCoordinateBase + "\nHost model candidates: " + HostCandidateCount +
                "\nProject-level CAD: " + (ExcludeCad ? "Exclude" : "Allow") + " (" + HostCadLinkCount + " links / " + HostCadImportCount + " imports in scope); 2D annotations disabled" +
                "\nLoaded links with resolved IFC sources: "
                + Links.Count(l => l.Loaded && !l.Nested && l.Kind == "ifc")
                + "\nUnresolved loaded links: " + Links.Count(l => l.Loaded && !l.Nested && l.Kind == "unresolved")
                + "\nNative RVT exports planned: " + Links.Count(l => l.Loaded && !l.Nested && l.Kind == "native-rvt-export")
                + "\nNative RVT still requiring separate IFC: " + Links.Count(l => l.Loaded && !l.Nested && l.Kind == "native-rvt")
                + "\nExcluded unloaded/nested: " + Links.Count(l => !l.Loaded || l.Nested)
                + "\nPlacement will be checked against matched IFC geometry after loading; manual validation remains required.";
        }
    }
}
