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
        public string DirectoryPath { get; set; }
        public string HostCoordinateBase { get; set; }
        public double[] HostSharedOriginMm { get; set; }
        public double HostProjectPositionAngleRadians { get; set; }
        public string HostActiveViewPhaseId { get; set; }
        public List<LinkRecord> Links { get; set; }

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

        public string[] TransferBlockers()
        {
            var loaded = Links.Where(l => l.Loaded && !l.Nested).ToArray();
            var errors = loaded.Where(l => l.Kind == "unresolved")
                .Select(l => "Unresolved link: " + l.InstanceName).ToList();
            // Revit can place the same IFC more than once. Sending a source once would lose instances.
            foreach (var duplicate in ModelPaths().GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1))
                errors.Add("Repeated IFC instance or duplicate basename: " + duplicate.Key);
            return errors.ToArray();
        }

        public void VerifySources()
        {
            if (!File.Exists(HostIfcPath) || new FileInfo(HostIfcPath).Length == 0)
                throw new IOException("Host IFC missing.");
            foreach (var link in Links.Where(l => l.Loaded && !l.Nested && l.Kind == "ifc"))
            {
                var current = new FileInfo(link.SourcePath);
                if (!current.Exists || current.Length != link.SourceBytes ||
                    current.LastWriteTimeUtc.ToString("o") != link.SourceLastWriteUtc)
                    throw new IOException("IFC changed since inventory: " + Path.GetFileName(link.SourcePath));
            }
        }

        public string Summary()
        {
            return "Host: " + HostTitle + "\nLoaded IFC instances with resolved sources: "
                + Links.Count(l => l.Loaded && !l.Nested && l.Kind == "ifc")
                + "\nUnresolved loaded links: " + Links.Count(l => l.Loaded && !l.Nested && l.Kind == "unresolved")
                + "\nExcluded native RVT: " + Links.Count(l => l.Loaded && !l.Nested && l.Kind == "native-rvt")
                + "\nExcluded unloaded/nested: " + Links.Count(l => !l.Loaded || l.Nested)
                + "\nPlacement will be checked against matched IFC geometry after loading; manual validation remains required.";
        }
    }
}
