using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Bcfier.OpenBim.Revit2024
{
    // Reflection over Autodesk's installed IFC UI assembly, not a second IFC exporter.
    // These small contract helpers also run against a fake configuration in smoke tests.
    internal static class IfcSetupPolicy
    {
        internal const string LegacyKey = "connector:0.5.1";
        internal const string NativePrefix = "native:";
        internal static int SelectionIndex(string remembered, IEnumerable<string> keys)
        {
            if (string.IsNullOrEmpty(remembered)) return -1;
            return Array.IndexOf(keys.ToArray(), remembered);
        }

        internal static object Get(object config, string property)
        {
            var p = config.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.Instance);
            if (p == null || !p.CanRead)
                throw new InvalidOperationException("Installed IFC exporter setup lacks " + property + ".");
            return p.GetValue(config, null);
        }

        internal static void Set(object config, string property, object value)
        {
            var p = config.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.Instance);
            if (p == null || p.GetSetMethod() == null)
                throw new InvalidOperationException("Installed IFC exporter setup cannot set " + property + ".");
            p.SetValue(config, value, null);
        }

        private static void SetEnum(object config, string property, string name)
        {
            var type = Get(config, property).GetType();
            if (!type.IsEnum || !Enum.IsDefined(type, name))
                throw new InvalidOperationException("Installed IFC exporter does not support " + property + "=" + name + ".");
            Set(config, property, Enum.Parse(type, name));
        }

        internal static object CopyForHost(object config, bool hasView, object viewId, object invalidViewId, long phase)
        {
            var clone = config.GetType().GetMethod("Clone", Type.EmptyTypes);
            if (clone == null) throw new InvalidOperationException("Installed IFC exporter does not support cloning a setup.");
            var effective = clone.Invoke(config, null);
            if (effective == null || ReferenceEquals(config, effective) || effective.GetType() != config.GetType())
                throw new InvalidOperationException("IFC setup could not be cloned independently.");
            // Preserve all other properties, including schema, tessellation, class exclusions,
            // site placement, classification and property-set settings.
            SetEnum(effective, "IFCFileType", "Ifc");
            SetEnum(effective, "ExportLinkedFiles", "DontExport");
            Set(effective, "StoreIFCGUID", false);
            Set(effective, "Export2DElements", false);
            Set(effective, "VisibleElementsOfCurrentView", hasView);
            bool useViewGeometry = hasView && (bool)Get(config, "UseActiveViewGeometry");
            Set(effective, "UseActiveViewGeometry", useViewGeometry);
            Set(effective, "ActiveViewId", useViewGeometry ? viewId : invalidViewId);
            Set(effective, "ActivePhaseId", phase);
            if (!hasView) Set(effective, "ExportRoomsInView", false);
            return effective;
        }

        internal static long ResolvePhase(bool hasView, long viewPhase, long requested, long[] phases)
        {
            if (phases == null || phases.Length == 0) throw new InvalidOperationException("No export phase available.");
            if (hasView)
            {
                if (!phases.Contains(viewPhase)) throw new InvalidOperationException("Selected view has no valid phase.");
                return viewPhase;
            }
            if (requested == -1) return phases.Last();
            if (!phases.Contains(requested)) throw new InvalidOperationException("IFC setup refers to a missing phase. Select a valid phase in Revit's IFC setup.");
            return requested;
        }

        internal static string Fingerprint(string key, string exporterIdentity, string effectiveJson, string viewId,
            string phase, params string[] externalInputs) =>
            NativeIfcCache.Key(new[] { "host-setup-v1", key, exporterIdentity, effectiveJson, viewId, phase }
                .Concat(externalInputs ?? new string[0]).ToArray());

        // JSON object member order is not an export setting. Keep every value and array order.
        internal static string CanonicalJson(string json)
        {
            return Json.Create().Serialize(CanonicalValue(Json.Create().DeserializeObject(json)));
        }

        private static object CanonicalValue(object value)
        {
            if (value is IDictionary<string, object> dictionary)
            {
                var ordered = new SortedDictionary<string, object>(StringComparer.Ordinal);
                foreach (var pair in dictionary) ordered.Add(pair.Key, CanonicalValue(pair.Value));
                return ordered;
            }
            if (value is IList list) return list.Cast<object>().Select(CanonicalValue).ToArray();
            return value;
        }

        internal static void VerifyFileInputs(string[] paths, string[] expected)
        {
            if (paths == null || expected == null || paths.Length != expected.Length ||
                !paths.Select(FileInput).SequenceEqual(expected, StringComparer.Ordinal))
                throw new InvalidOperationException("Enabled IFC setup mapping/property-set inputs changed. Reselect the setup before export.");
        }

        internal static string FileInput(string path)
        {
            // Do not quietly accept a missing enabled external mapping file.
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || !File.Exists(path))
                throw new IOException("Enabled IFC setup file is missing or not an absolute path: " + path);
            return NativeIfcCache.Key(path, IfcLinkSources.Digest(path));
        }
    }
}
