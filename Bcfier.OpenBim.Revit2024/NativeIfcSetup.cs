using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;

namespace Bcfier.OpenBim.Revit2024
{
    internal sealed class IfcSetup
    {
        private readonly object configuration;
        private readonly PropertyInfo exporterDocument;
        internal string Key { get; }
        internal string Name { get; }
        internal bool IsLegacy => configuration == null;
        internal string Label => IsLegacy ? Name : Name + " — " + IfcSetupPolicy.Get(configuration, "IFCVersion") +
            " | Tessellation " + IfcSetupPolicy.Get(configuration, "TessellationLevelOfDetail") +
            " | View geometry " + ((bool)IfcSetupPolicy.Get(configuration, "UseActiveViewGeometry") ? "on" : "off");

        private IfcSetup(string name, object config, PropertyInfo documentProperty)
        {
            Name = name; configuration = config; exporterDocument = documentProperty;
            Key = config == null ? IfcSetupPolicy.LegacyKey : IfcSetupPolicy.NativePrefix + name;
        }

        // Only use Autodesk's already-loaded IFC UI assembly; do not load DLLs from disk,
        // alter binding redirects, register another exporter or edit saved configurations.
        internal static IfcSetup[] Read(Document doc, out string notice)
        {
            var legacy = new IfcSetup("Connector v0.5.1 — IFC4 Reference View (legacy)", null, null);
            try
            {
                const string ns = "BIM.IFC.Export.UI.";
                var assemblies = AppDomain.CurrentDomain.GetAssemblies()
                    .Where(a => !a.IsDynamic && a.GetName().Name == "IFCExporterUIOverride" &&
                        a.GetType(ns + "IFCExportConfiguration", false) != null).ToArray();
                if (assemblies.Length != 1)
                    throw new InvalidOperationException(assemblies.Length == 0 ? "Native IFC setup UI assembly is not loaded. Open File > Export > IFC, then cancel and retry." :
                        "More than one IFC setup UI assembly is loaded. Resolve the exporter version conflict before using native setups.");
                var assembly = assemblies[0];
                var configType = assembly.GetType(ns + "IFCExportConfiguration", true);
                var mapType = assembly.GetType(ns + "IFCExportConfigurationsMap", true);
                var appType = assembly.GetType(ns + "IFCCommandOverrideApplication", true);
                var docProperty = appType.GetProperty("TheDocument", BindingFlags.Public | BindingFlags.Static);
                if (docProperty == null || docProperty.PropertyType != typeof(Document) || docProperty.GetSetMethod(true) == null)
                    throw new InvalidOperationException("Native IFC configuration document context is incompatible.");
                var setups = WithDocument(docProperty, doc, () =>
                {
                    var map = Activator.CreateInstance(mapType);
                    var inSession = configType.GetMethod("GetInSession", Type.EmptyTypes).Invoke(null, null);
                    mapType.GetMethod("AddOrReplace", new[] { configType }).Invoke(map, new[] { inSession });
                    mapType.GetMethod("AddBuiltInConfigurations", Type.EmptyTypes).Invoke(map, null);
                    mapType.GetMethod("AddSavedConfigurations", Type.EmptyTypes).Invoke(map, null);
                    var values = (IEnumerable)mapType.GetProperty("Values").GetValue(map, null);
                    return values.Cast<object>().Select(config =>
                    {
                        // Snapshot without modifying the native map or in-session configuration.
                        var cloned = configType.GetMethod("Clone", Type.EmptyTypes).Invoke(config, null);
                        if (cloned == null || ReferenceEquals(config, cloned)) throw new InvalidOperationException("Native setup clone failed.");
                        return new IfcSetup((string)IfcSetupPolicy.Get(cloned, "Name"), cloned, docProperty);
                    }).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                });
                if (setups.Length == 0 || setups.Any(s => string.IsNullOrWhiteSpace(s.Name)) ||
                    setups.Select(s => s.Key).Distinct(StringComparer.Ordinal).Count() != setups.Length)
                    throw new InvalidOperationException("Native IFC setup names are missing or ambiguous.");
                // Check the contract needed to display the dropdown before returning it.
                foreach (var setup in setups) { var label = setup.Label; }
                notice = "Select the same named IFC setup used for manual Revit export. The native UI map includes saved, built-in and in-session setups.";
                return setups.Concat(new[] { legacy }).ToArray();
            }
            catch (Exception ex)
            {
                notice = "Native IFC setups unavailable: " + ex.GetBaseException().Message + " Select the legacy setup explicitly only if intended.";
                return new[] { legacy };
            }
        }

        private static T WithDocument<T>(PropertyInfo property, Document doc, Func<T> action)
        {
            var previous = property.GetValue(null, null);
            var setter = property.GetSetMethod(true);
            setter.Invoke(null, new object[] { doc });
            try { return action(); }
            finally { setter.Invoke(null, new[] { previous }); }
        }

        private static string Serialize(object config) =>
            (string)config.GetType().GetMethod("SerializeConfigToJson", Type.EmptyTypes).Invoke(config, null);

        internal long ResolvePhase(Document doc, View3D view)
        {
            long viewPhase = view?.get_Parameter(BuiltInParameter.VIEW_PHASE)?.AsElementId()?.Value ?? -1;
            long requested = IsLegacy ? -1 : (long)IfcSetupPolicy.Get(configuration, "ActivePhaseId");
            return IfcSetupPolicy.ResolvePhase(view != null, viewPhase, requested, doc.Phases.Cast<Phase>().Select(p => p.Id.Value).ToArray());
        }

        internal static ProjectLocation ResolveSite(Document doc, string site)
        {
            var location = string.IsNullOrEmpty(site) ? doc.ActiveProjectLocation :
                doc.ProjectLocations.Cast<ProjectLocation>().SingleOrDefault(p => p.Name == site);
            if (location == null) throw new InvalidOperationException("IFC setup refers to a missing project location: " + site);
            return location;
        }

        internal PreparedIfcSetup Prepare(Document doc, View3D view)
        {
            try
            {
                long phase = ResolvePhase(doc, view);
                var phaseText = phase.ToString(CultureInfo.InvariantCulture);
                if (IsLegacy)
                    return new PreparedIfcSetup(this, null, null, null, phaseText, "Shared",
                        IfcSetupPolicy.Fingerprint(Key, "connector", "IFC4RV;shared;2D=no;links=no", view?.UniqueId, phaseText),
                        Label + "\r\nLegacy connector options; no native setup applied.", doc, view,
                        null, ResolveSite(doc, null).UniqueId, new string[0], new string[0]);
                var effective = IfcSetupPolicy.CopyForHost(configuration, view != null, view?.Id ?? ElementId.InvalidElementId,
                    ElementId.InvalidElementId, phase);
                // Only plain STEP IFC is consumed by the connector. Native schema/representation
                // detail is retained. The source UI config is not edited or saved.
                if (effective.GetType().GetMethod("UpdateOptions", new[] { typeof(IFCExportOptions), typeof(ElementId) }) == null)
                    throw new InvalidOperationException("Native IFC UpdateOptions API is incompatible.");
                var site = (string)IfcSetupPolicy.Get(effective, "SelectedSite");
                var location = ResolveSite(doc, site);
                var sitePlacement = IfcSetupPolicy.Get(effective, "SitePlacement").ToString();
                var assembly = effective.GetType().Assembly;
                var sourceJson = Serialize(configuration);
                var effectiveJson = Serialize(effective);
                var paths = new[] { "ExportUserDefinedPsets", "ExportUserDefinedParameterMapping" }
                    .Where(name => (bool)IfcSetupPolicy.Get(effective, name))
                    .Select(name => (string)IfcSetupPolicy.Get(effective, name + "FileName")).ToArray();
                var inputs = paths.Select(IfcSetupPolicy.FileInput).ToArray();
                var fingerprint = IfcSetupPolicy.Fingerprint(Key, assembly.FullName + ":" + assembly.ManifestModule.ModuleVersionId,
                    IfcSetupPolicy.CanonicalJson(effectiveJson), view?.UniqueId, phaseText, inputs);
                return new PreparedIfcSetup(this, effective, sourceJson, effectiveJson, phaseText, sitePlacement, fingerprint,
                    Label + "\r\nNative UpdateOptions; coordinate basis: " + sitePlacement + "; site: " + (site ?? "(active)") +
                    "; effective view geometry: " + IfcSetupPolicy.Get(effective, "UseActiveViewGeometry") +
                    "\r\nView scope: " + (view == null ? "(full model)" : view.Name + " [ID " + view.Id.Value + "]") +
                    "\r\nPhase: " + doc.GetElement(new ElementId(phase))?.Name +
                    ". Connector overrides: plain IFC, no links/2D/GUID writeback, selected view/phase. No native-profile cache.",
                    doc, view, site, location.UniqueId, paths, inputs);
            }
            catch (Exception ex) { throw new InvalidOperationException("Cannot apply IFC setup '" + Name + "': " + ex.GetBaseException().Message, ex); }
        }

        internal void Apply(Document doc, object effective, IFCExportOptions options, View3D view)
        {
            WithDocument(exporterDocument, doc, () =>
            {
                effective.GetType().GetMethod("UpdateOptions", new[] { typeof(IFCExportOptions), typeof(ElementId) })
                    .Invoke(effective, new object[] { options, view?.Id ?? ElementId.InvalidElementId });
                return true;
            });
        }

        public override string ToString() => Label;
    }

    internal sealed class PreparedIfcSetup
    {
        internal IfcSetup Setup { get; }
        private readonly object effective;
        internal string Phase { get; }
        internal string CoordinateBase { get; }
        internal string Fingerprint { get; }
        internal string Description { get; }
        private readonly string originalJson, effectiveJson;
        private readonly Document owner;
        private readonly string viewUniqueId, siteName, siteUniqueId;
        private readonly string[] inputPaths, inputFingerprints;

        internal PreparedIfcSetup(IfcSetup setup, object config, string original, string json, string phase, string coordinateBase,
            string fingerprint, string description, Document doc, View3D view, string site, string locationUniqueId,
            string[] paths, string[] inputs)
        {
            Setup = setup; effective = config; originalJson = original; effectiveJson = json; Phase = phase; CoordinateBase = coordinateBase;
            Fingerprint = fingerprint; Description = description;
            owner = doc; viewUniqueId = view?.UniqueId; siteName = site; siteUniqueId = locationUniqueId;
            inputPaths = paths; inputFingerprints = inputs;
        }

        // The modal command owns a private clone. Never regenerate it just to compare
        // a second serialization: export exactly the configuration the user confirmed.
        // Revalidate the live dependencies that can actually change independently.
        internal void Validate(Document doc, View3D view)
        {
            if (doc == null || !owner.IsValidObject || !(ReferenceEquals(owner, doc) || owner.Equals(doc)) ||
                viewUniqueId != view?.UniqueId || (view != null && !ExportCandidates.ValidView(view)) ||
                Phase != Setup.ResolvePhase(doc, view).ToString(CultureInfo.InvariantCulture))
                throw new InvalidOperationException("IFC setup scope, document or phase changed. Reselect the setup before export.");
            if (IfcSetup.ResolveSite(doc, siteName).UniqueId != siteUniqueId)
                throw new InvalidOperationException("IFC setup project location changed. Reselect the setup before export.");
            IfcSetupPolicy.VerifyFileInputs(inputPaths, inputFingerprints);
        }

        internal void Write(string folder)
        {
            File.WriteAllText(Path.Combine(folder, "ifc-setup.txt"), Description + "\r\nFingerprint: " + Fingerprint +
                "\r\nProfile phase ID: " + Phase + "\r\nOriginal IFC sources and separate native RVT exports are not affected.");
            WriteOrRemove(Path.Combine(folder, "ifc-setup-original.json"), originalJson);
            WriteOrRemove(Path.Combine(folder, "ifc-setup-effective.json"), effectiveJson);
        }

        private static void WriteOrRemove(string path, string content)
        {
            if (content != null) File.WriteAllText(path, content);
            else if (File.Exists(path)) File.Delete(path);
        }

        internal IFCExportOptions Options(Document doc, View3D view, long[] ids)
        {
            Validate(doc, view);
            if (Setup.IsLegacy) return CoordinationPackage.LegacyHostOptions(view, Phase, ids);
            var options = new IFCExportOptions();
            try
            {
                Setup.Apply(doc, effective, options, view);
                // Autodesk's UI supplies ExportingLinks separately from UpdateOptions.
                options.AddOption("ExportingLinks", "DontExport");
                if (options.FilterViewId.Value != (view?.Id.Value ?? ElementId.InvalidElementId.Value))
                    throw new InvalidOperationException("Native IFC setup did not apply the requested view scope.");
                ExportCandidates.ApplyIds(options, ids);
                return options;
            }
            catch (Exception ex)
            {
                options.Dispose();
                throw new InvalidOperationException("Native IFC UpdateOptions failed; no fallback export started: " + ex.GetBaseException().Message, ex);
            }
        }
    }
}
