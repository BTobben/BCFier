using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace Bcfier.OpenBim.Revit2024
{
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

        internal static bool IsPhysical(Element e, View view = null) =>
            e.Category != null && e.Category.CategoryType == CategoryType.Model &&
            !e.ViewSpecific && !(e is RevitLinkInstance) && (view == null || !e.IsHidden(view));

        internal static IEnumerable<Element> Physical(Document doc, View view = null, bool excludeCad = false)
        {
            var collector = view == null ? new FilteredElementCollector(doc) : new FilteredElementCollector(doc, view.Id);
            return collector.WhereElementIsNotElementType()
                .Where(e => IsPhysical(e, view) && (!excludeCad || !(e is ImportInstance)));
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
        internal static List<ControlElement> Sample(Document doc, Transform placement, bool native, View view = null, bool excludeCad = false)
        {
            var candidates = new List<ControlElement>();
            foreach (var e in Physical(doc, view, excludeCad))
            {
                try
                {
                    // For imported IFCs many model elements have no usable original identity.
                    // Check the cheap retained parameter before invoking bounding-box geometry.
                    var p = e.get_Parameter(BuiltInParameter.IFC_GUID);
                    string preferred = p?.StorageType == StorageType.String ? p.AsString() : null;
                    string guid = IfcIdentity.Valid(preferred) ? preferred : null;
                    if (guid == null)
                    {
                        var ids = Identities(e, native).ToArray();
                        if (ids.Length == 1) guid = ids[0];
                    }
                    if (guid == null) continue;
                    var box = e.get_BoundingBox(view);
                    if (box == null || !box.Enabled || box.Min.DistanceTo(box.Max) < 0.01) continue;
                    var center = placement.OfPoint(box.Transform.OfPoint((box.Min + box.Max) * 0.5));
                    bool datum = e is DatumPlane || e is BasePoint || e is InternalOrigin || e is ReferencePoint || e is SpatialElement;
                    candidates.Add(new ControlElement { Guid = guid, UniqueId = e.UniqueId, HostCenterMetres = Metres(center),
                        CategoryName = e.Category?.Name, ElementClass = e.GetType().Name, DatumLike = datum });
                }
                catch (Autodesk.Revit.Exceptions.ArgumentException) { }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { }
            }
            return ControlSampler.Select(candidates);
        }
    }
}
