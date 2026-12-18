using System;
using System.Collections.Generic;
using System.Linq;

namespace Bcfier.OpenBim.Revit2024
{
    internal sealed class PointPair
    {
        public double[] From { get; set; }
        public double[] To { get; set; }
    }

    // Metres, right-handed XYZ, yaw only. No scaling, shear or reflection.
    internal sealed class RigidPlacement
    {
        internal const double ToleranceMetres = 0.010;
        internal double Angle { get; private set; }
        internal double[] Offset { get; private set; }
        internal double MaxError { get; private set; }
        internal int Count { get; private set; }

        internal double[] Map(double[] p)
        {
            double c = Math.Cos(Angle), s = Math.Sin(Angle);
            return new[] { c * p[0] - s * p[1] + Offset[0],
                s * p[0] + c * p[1] + Offset[1], p[2] + Offset[2] };
        }

        internal static RigidPlacement Fit(IList<PointPair> pairs)
        {
            if (pairs.Count < 4) throw new InvalidOperationException("At least four matched control elements required.");
            if (pairs.Any(p => !Valid(p.From) || !Valid(p.To)))
                throw new InvalidOperationException("Invalid control point.");
            CheckSpread(pairs.Select(p => p.From).ToArray());
            CheckSpread(pairs.Select(p => p.To).ToArray());
            var a = Mean(pairs.Select(p => p.From));
            var b = Mean(pairs.Select(p => p.To));
            double cross = 0, dot = 0;
            foreach (var pair in pairs)
            {
                double x = pair.From[0] - a[0], y = pair.From[1] - a[1];
                double u = pair.To[0] - b[0], v = pair.To[1] - b[1];
                cross += x * v - y * u;
                dot += x * u + y * v;
            }
            if (Math.Abs(cross) + Math.Abs(dot) < 1e-8)
                throw new InvalidOperationException("Indeterminate placement rotation.");
            var angle = Math.Atan2(cross, dot);
            double c = Math.Cos(angle), s = Math.Sin(angle);
            var fit = new RigidPlacement
            {
                Angle = angle,
                Offset = new[] { b[0] - (c * a[0] - s * a[1]), b[1] - (s * a[0] + c * a[1]), b[2] - a[2] },
                Count = pairs.Count
            };
            fit.MaxError = pairs.Max(p => Distance(fit.Map(p.From), p.To));
            if (fit.MaxError > ToleranceMetres)
                throw new InvalidOperationException("Control-point residual " +
                    (fit.MaxError * 1000).ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
                    + " mm exceeds the 10 mm preview limit. Check origin, units and model revision.");
            return fit;
        }

        internal static double[] Mean(IEnumerable<double[]> values)
        {
            var a = values.ToArray();
            return Enumerable.Range(0, 3).Select(i => a.Average(p => p[i])).ToArray();
        }

        internal static double Distance(double[] a, double[] b)
        {
            return Math.Sqrt(Enumerable.Range(0, 3).Sum(i => Math.Pow(a[i] - b[i], 2)));
        }

        private static bool Valid(double[] p)
        {
            return p != null && p.Length == 3 && p.All(x => !double.IsNaN(x) && !double.IsInfinity(x));
        }

        // A farthest XY pair and a third point off that line. Reject a nearly collinear route:
        // excellent residuals along one pipe cannot prove rotation/handedness across a building.
        private static void CheckSpread(double[][] points)
        {
            double best = 0; double[] start = points[0], end = points[0];
            foreach (var a in points) foreach (var b in points)
            {
                var d = Math.Sqrt(Math.Pow(b[0] - a[0], 2) + Math.Pow(b[1] - a[1], 2));
                if (d > best) { best = d; start = a; end = b; }
            }
            if (best < 1.0) throw new InvalidOperationException("Control elements span less than 1 m in plan.");
            var perpendicular = points.Max(p => Math.Abs((end[0] - start[0]) * (p[1] - start[1])
                - (end[1] - start[1]) * (p[0] - start[0])) / best);
            if (perpendicular < 0.3) throw new InvalidOperationException("Control elements nearly collinear in plan.");
        }
    }

    internal static class IfcIdentity
    {
        private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";
        internal static bool Valid(string s)
        {
            return s != null && s.Length == 22 && s[0] >= '0' && s[0] <= '3' && s.All(c => Alphabet.IndexOf(c) >= 0);
        }

        // IFC compressed GUID: encode the UUID in network byte order as a 128-bit integer.
        // This avoids .NET Guid.ToByteArray's mixed endian layout.
        internal static string Compress(Guid guid)
        {
            string hex = guid.ToString("N");
            var bytes = Enumerable.Range(0, 16).Select(i => Convert.ToInt32(hex.Substring(2*i, 2), 16)).ToArray();
            var result = new char[22];
            for (int j = 21; j >= 0; j--)
            {
                int carry = 0;
                for (int i = 0; i < bytes.Length; i++)
                {
                    int n = (carry << 8) | bytes[i];
                    bytes[i] = n / 64;
                    carry = n % 64;
                }
                result[j] = Alphabet[carry];
            }
            return new string(result);
        }
    }
}
