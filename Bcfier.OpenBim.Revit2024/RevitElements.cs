using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Bcfier.OpenBim.Revit2024
{
    public sealed class ControlElement
    {
        public string Guid { get; set; }
        public string UniqueId { get; set; }
        public double[] HostCenterMetres { get; set; }
    }

    internal static class RevitElements
    {
        internal static IEnumerable<string> Identities(Element element, bool native)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var p = element.get_Parameter(BuiltInParameter.IFC_GUID);
            if (p != null && p.StorageType == StorageType.String && IfcIdentity.Valid(p.AsString()))
                ids.Add(p.AsString());
            // Only unique exact IFC identities; never use the cached RVT element's export id.
            foreach (var name in new[] { "IfcGUID", "IFC GUID", "GlobalId" })
                foreach (var candidate in element.GetParameters(name))
                    if (candidate.StorageType == StorageType.String && IfcIdentity.Valid(candidate.AsString()))
                        ids.Add(candidate.AsString());
            if (native)
            {
                try
                {
                    var exported = ExportUtils.GetExportId(element.Document, element.Id);
                    if (exported != Guid.Empty) ids.Add(IfcIdentity.Compress(exported));
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
            }
            return ids;
        }

        internal static IEnumerable<Element> Physical(Document doc)
        {
            return new FilteredElementCollector(doc).WhereElementIsNotElementType()
                .Where(e => e.Category != null && e.Category.CategoryType == CategoryType.Model &&
                    !e.ViewSpecific && !(e is RevitLinkInstance));
        }

        internal static double[] Metres(XYZ p)
        {
            return new[] { p.X * 0.3048, p.Y * 0.3048, p.Z * 0.3048 };
        }

        internal static XYZ[] Corners(BoundingBoxXYZ box, Transform placement)
        {
            var list = new List<XYZ>();
            foreach (double x in new[] { box.Min.X, box.Max.X })
                foreach (double y in new[] { box.Min.Y, box.Max.Y })
                    foreach (double z in new[] { box.Min.Z, box.Max.Z })
                        list.Add(placement.OfPoint(box.Transform.OfPoint(new XYZ(x,y,z))));
            return list.ToArray();
        }

        // Candidate centres are sampled in the source geometry frame, then moved by Revit's
        // actual instance transform. Compare multiple spatially distributed matching GUIDs.
        internal static List<ControlElement> Sample(Document doc, Transform placement, bool native)
        {
            var candidates = new List<ControlElement>();
            foreach (var e in Physical(doc))
            {
                try
                {
                    var box = e.get_BoundingBox(null);
                    if (box == null || !box.Enabled || box.Min.DistanceTo(box.Max) < 0.01) continue;
                    var ids = Identities(e, native).ToArray();
                    // Prefer IFC_GUID; two competing identities are not a safe control point.
                    var p = e.get_Parameter(BuiltInParameter.IFC_GUID);
                    string preferred = p?.StorageType == StorageType.String ? p.AsString() : null;
                    string guid = IfcIdentity.Valid(preferred) ? preferred : ids.Length == 1 ? ids[0] : null;
                    if (guid == null) continue;
                    var center = placement.OfPoint(box.Transform.OfPoint((box.Min + box.Max) * 0.5));
                    candidates.Add(new ControlElement { Guid = guid, UniqueId = e.UniqueId, HostCenterMetres = Metres(center) });
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
            }
            // Drop duplicate GUIDs within a model; sample the farthest point from those already chosen.
            var unique = candidates.GroupBy(c => c.Guid, StringComparer.Ordinal).Where(g => g.Count() == 1)
                .Select(g => g.First()).OrderBy(c => c.Guid, StringComparer.Ordinal).ToList();
            var selected = new List<ControlElement>();
            if (unique.Count == 0) return selected;
            selected.Add(unique[0]); unique.RemoveAt(0);
            while (unique.Count > 0 && selected.Count < 14)
            {
                var next = unique.OrderByDescending(c => selected.Min(s =>
                    RigidPlacement.Distance(c.HostCenterMetres, s.HostCenterMetres))).First();
                selected.Add(next); unique.Remove(next);
            }
            return selected;
        }
    }
}
