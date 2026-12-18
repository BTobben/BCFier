using System;
using System.Collections.Generic;
using System.Linq;

namespace Bcfier.OpenBim.Revit2024
{
    internal static class ControlSampler
    {
        internal static List<ControlElement> Select(IEnumerable<ControlElement> candidates)
        {
            var unique = candidates.Where(c => IfcIdentity.Valid(c.Guid) && c.HostCenterMetres != null &&
                    c.HostCenterMetres.Length == 3 && c.HostCenterMetres.All(x => !double.IsNaN(x) && !double.IsInfinity(x)))
                .GroupBy(c => c.Guid, StringComparer.Ordinal).Where(g => g.Count() == 1)
                .Select(g => g.First()).OrderBy(c => c.Guid, StringComparer.Ordinal).ToList();
            var physical = unique.Where(c => !c.DatumLike).ToList();
            // Revit-created levels, grids, reference points etc. may not have their own
            // source STEP root or usable bounds. Prefer physical elements, but don't
            // throw out a legitimately datum-only model such as a separate grids RVT.
            if (physical.Count >= 4)
            {
                var best = Spread(physical);
                try
                {
                    RigidPlacement.Fit(best.Select(c => new PointPair { From = c.HostCenterMetres, To = c.HostCenterMetres }).ToList());
                    return best;
                }
                catch (InvalidOperationException) { }
            }
            return Spread(unique);
        }

        // Deterministic greedy farthest-point sampling, O(n * 14) rather than repeatedly
        // sorting every remaining object and recalculating all previous distances.
        private static List<ControlElement> Spread(List<ControlElement> candidates)
        {
            var selected = new List<ControlElement>();
            if (candidates.Count == 0) return selected;
            var nearest = Enumerable.Repeat(double.PositiveInfinity, candidates.Count).ToArray();
            int next = 0;
            while (next >= 0 && selected.Count < 14)
            {
                var p = candidates[next].HostCenterMetres;
                selected.Add(candidates[next]);
                nearest[next] = -1;
                int farthest = -1;
                double best = -1;
                for (int i = 0; i < candidates.Count; i++)
                {
                    if (nearest[i] < 0) continue;
                    var q = candidates[i].HostCenterMetres;
                    double dx = p[0] - q[0], dy = p[1] - q[1], dz = p[2] - q[2];
                    nearest[i] = Math.Min(nearest[i], dx * dx + dy * dy + dz * dz);
                    if (nearest[i] > best) { best = nearest[i]; farthest = i; }
                }
                next = farthest;
            }
            return selected;
        }
    }
}
