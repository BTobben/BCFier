using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;

namespace Bcfier.OpenBim.Revit2024
{
    internal sealed class ExportCandidates
    {
        internal DiagnosticElement[] ModelCandidates;
        internal long[] ScopeIds, CadIds, ExcludedCadIds, ExplicitIds;
        internal int CadLinks, CadImports, RvtLinks;
        internal CandidateCount[] Categories, Worksets;

        internal static bool ValidView(View3D view) => view != null && !view.IsTemplate && !view.IsPerspective &&
            !view.IsTemporaryHideIsolateActive() && FilteredElementCollector.IsViewValidForElementIteration(view.Document, view.Id);

        internal static ExportCandidates Inspect(Document doc, View3D view, bool excludeCad)
        {
            if (view != null && !ValidView(view)) throw new InvalidOperationException("Choose an orthographic 3D view without temporary hide/isolate.");
            // Match the native exporter's view collector. Do not query solid geometry or bounding boxes.
            var collector = view == null ? new FilteredElementCollector(doc) : new FilteredElementCollector(doc, view.Id);
            var all = collector.WhereElementIsNotElementType().Where(e => view == null || !e.IsHidden(view)).ToArray();
            var cad = all.OfType<ImportInstance>().ToArray();
            var scope = all.Where(e => !(e is RevitLinkInstance)).ToArray();
            long[] cadIds = cad.Select(e => e.Id.Value).OrderBy(id => id).ToArray();
            var scopeIds = ExportPolicy.EligibleIds(scope.Where(e => e.Id.Value > 0).Select(e => e.Id.Value), cadIds, excludeCad);
            var models = DiagnosticExport.Metadata(doc, scope.Where(e =>
                RevitElements.IsPhysical(e, view) && (!excludeCad || !(e is ImportInstance))));
            return new ExportCandidates {
                ModelCandidates = models, ScopeIds = scopeIds, CadIds = cadIds,
                ExcludedCadIds = excludeCad ? cadIds : new long[0],
                // Keep Autodesk's normal collector whenever no CAD must be removed.
                // With CAD removal, the 2024 exporter consumes a non-empty ID list instead.
                ExplicitIds = excludeCad && cadIds.Length != 0 ? scopeIds : null,
                CadLinks = cad.Count(e => e.IsLinked), CadImports = cad.Count(e => !e.IsLinked),
                RvtLinks = all.Count(e => e is RevitLinkInstance),
                Categories = ExportPolicy.Counts(models, e => e.Category),
                Worksets = ExportPolicy.Counts(models, e => e.Workset)
            };
        }

        internal void Validate()
        {
            if (ModelCandidates.Length == 0 || ScopeIds.Length == 0)
                throw new InvalidOperationException("No host model candidates remain in this export scope. Choose another view or change the CAD policy.");
            if (ExplicitIds != null) ExportPolicy.IdOption(ExplicitIds);
        }

        internal static void ApplyIds(IFCExportOptions options, long[] ids)
        {
            if (ids == null) return;
            var pair = ExportPolicy.IdOption(ids);
            options.AddOption(pair.Key, pair.Value);
        }

        internal void Write(string folder, string prefix)
        {
            DiagnosticPlan.WriteInventory(Path.Combine(folder, prefix + "-candidates.csv"), ModelCandidates);
            File.WriteAllLines(Path.Combine(folder, prefix + "-excluded-cad-ids.txt"), ExcludedCadIds.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            var directPath = Path.Combine(folder, prefix + "-direct-export-ids.txt");
            if (ExplicitIds != null)
                File.WriteAllLines(directPath, ExplicitIds.Select(id => id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            else if (File.Exists(directPath)) File.Delete(directPath);
            File.WriteAllLines(Path.Combine(folder, prefix + "-candidate-counts.txt"), new[] {
                "Candidate model elements: " + ModelCandidates.Length, "CAD links/imports in scope: " + CadLinks + "/" + CadImports,
                "Excluded CAD instances: " + ExcludedCadIds.Length, "Revit link instances in scope (not exported): " + RvtLinks,
                "These are collector candidates, not IFC entity counts.", "", "By category"
            }.Concat(Categories.Select(c => c.Count + "\t" + c.Name)).Concat(new[] { "", "By workset" })
                .Concat(Worksets.Select(c => c.Count + "\t" + c.Name)));
        }

        // Direct importer exclusion is not proof of no embedded family CAD. Reject a known
        // excluded CAD GlobalId if it nevertheless appears; generated IDs may differ.
        internal static void CheckExcludedCad(Document doc, string ifc, IEnumerable<long> excludedIds, string report)
        {
            var ids = excludedIds.ToArray();
            if (ids.Length == 0) return;
            var guids = new HashSet<string>(StringComparer.Ordinal);
            foreach (long id in ids)
            {
                var element = doc.GetElement(new ElementId(id));
                if (element == null) continue;
                try { guids.UnionWith(RevitElements.Identities(element, true)); }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
            }
            var found = IfcSourceControls.Confirm(ifc, guids);
            File.WriteAllLines(report, new[] {
                "Excluded project-level CAD instances: " + ids.Length, "Known candidate GlobalIds: " + guids.Count,
                "Known excluded GlobalIds found in IFC: " + found.Count,
                "Absence of known IDs is not proof that generated or family-embedded CAD geometry is absent."
            }.Concat(found));
            if (found.Count != 0)
                throw new InvalidOperationException("The generated IFC still contains known excluded CAD identities. No transfer: inspect " + report);
        }
    }
}
