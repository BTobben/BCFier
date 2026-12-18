using System;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;

namespace Bcfier.OpenBim.Revit2024
{
    internal static class HostExportCache
    {
        private static readonly HostIfcReuse cache = new HostIfcReuse();
        private static Document owner;
        // Clear on any document change, including edits/undo/redo in other loaded documents.
        internal static void Changed(object sender, DocumentChangedEventArgs e) => Clear();
        internal static void Closing(object sender, DocumentClosingEventArgs e) => Clear();
        internal static void Clear() { cache.Clear(); owner = null; }

        private static string State(Document doc)
        {
            if (doc == null || doc.IsModified || string.IsNullOrWhiteSpace(doc.PathName)) return null;
            string revision;
            using (var version = Document.GetDocumentVersion(doc))
            {
                if (version.VersionGUID == Guid.Empty) return null;
                revision = version.VersionGUID.ToString("D") + ":" + version.NumberOfSaves;
            }
            var worksets = doc.IsWorkshared ? new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).ToWorksets()
                .Select(w => w.Id.IntegerValue.ToString(CultureInfo.InvariantCulture) + ":" + w.IsOpen).OrderBy(s => s).ToArray() : new string[0];
            return NativeIfcCache.Key(doc.ProjectInformation.UniqueId, doc.PathName, revision,
                doc.ActiveProjectLocation?.UniqueId, string.Join("|", worksets));
        }
        private static string TransformKey(Transform transform) =>
            string.Join("|", new[] { transform.Origin, transform.BasisX, transform.BasisY, transform.BasisZ }
                .SelectMany(v => new[] { v.X, v.Y, v.Z }).Select(d => d.ToString("R", CultureInfo.InvariantCulture)));

        internal static string Fingerprint(Document doc, CoordinationPackage package, View3D view)
        {
            if (view != null || package.HostIfcSetupKey != IfcSetupPolicy.LegacyKey) return null; // visibility and detail changes are intentionally never cached
            try
            {
                var state = State(doc);
                if (state == null) return null;
                var linkStates = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>()
                    .OrderBy(x => x.UniqueId).Select(instance =>
                    {
                        var linked = instance.GetLinkDocument();
                        var linkedState = linked == null ? "unloaded" : State(linked);
                        return linkedState == null ? null : NativeIfcCache.Key(instance.UniqueId, linkedState,
                            TransformKey(instance.GetTotalTransform()));
                    }).ToArray();
                if (linkStates.Any(s => s == null)) return null;
                var exporter = AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.IndexOf("IFC", StringComparison.OrdinalIgnoreCase) >= 0)
                    .Select(a => a.FullName + ":" + a.ManifestModule.ModuleVersionId).OrderBy(n => n).ToArray();
                return NativeIfcCache.Key("host-ifc4rv-shared-no-links-2d-off-v3", package.HostIfcSetupFingerprint, package.ExcludeCad.ToString(), state, package.HostActiveViewPhaseId,
                    doc.Application.VersionBuild, string.Join("|", exporter), string.Join("|", linkStates),
                    Json.Create().Serialize(package.HostSharedOriginMm), package.HostProjectPositionAngleRadians.ToString("R", CultureInfo.InvariantCulture));
            }
            catch (Exception) { return null; }
        }
        internal static bool TryCopy(Document doc, string key, string target, out string sha)
        {
            sha = null;
            return owner != null && owner.IsValidObject && (ReferenceEquals(owner, doc) || owner.Equals(doc)) && cache.TryCopy(key, target, out sha);
        }
        internal static bool Register(Document doc, string key, string target)
        {
            Clear();
            if (!cache.Register(key, target)) return false;
            owner = doc; return true;
        }
    }
}
