using System;
using Autodesk.Revit.DB;

namespace RevitCommandDispatcher.Geometry
{
    public static class SegmentMath
    {
        private const double Epsilon = 1e-12;

        /// <summary>
        /// Shortest distance between segments p1-q1 and p2-q2, with the closest point on each
        /// (Ericson, Real-Time Collision Detection, 5.1.9).
        /// </summary>
        public static double ClosestDistance(XYZ p1, XYZ q1, XYZ p2, XYZ q2, out XYZ c1, out XYZ c2)
        {
            var d1 = q1 - p1;
            var d2 = q2 - p2;
            var r = p1 - p2;
            var a = d1.DotProduct(d1);
            var e = d2.DotProduct(d2);
            var f = d2.DotProduct(r);
            double s, t;

            if (a <= Epsilon && e <= Epsilon)
            {
                s = 0;
                t = 0;
            }
            else if (a <= Epsilon)
            {
                s = 0;
                t = Clamp01(f / e);
            }
            else
            {
                var c = d1.DotProduct(r);
                if (e <= Epsilon)
                {
                    t = 0;
                    s = Clamp01(-c / a);
                }
                else
                {
                    var b = d1.DotProduct(d2);
                    var denominator = a * e - b * b;
                    s = denominator > Epsilon ? Clamp01((b * f - c * e) / denominator) : 0;
                    t = (b * s + f) / e;
                    if (t < 0)
                    {
                        t = 0;
                        s = Clamp01(-c / a);
                    }
                    else if (t > 1)
                    {
                        t = 1;
                        s = Clamp01((b - c) / a);
                    }
                }
            }

            c1 = p1 + d1 * s;
            c2 = p2 + d2 * t;
            return c1.DistanceTo(c2);
        }

        /// <summary>|cos| of the angle between two segment directions; 0 when either is degenerate.</summary>
        public static double AbsCosine(XYZ p1, XYZ q1, XYZ p2, XYZ q2)
        {
            var d1 = q1 - p1;
            var d2 = q2 - p2;
            var lengths = d1.GetLength() * d2.GetLength();
            return lengths <= Epsilon ? 0 : Math.Abs(d1.DotProduct(d2)) / lengths;
        }

        private static double Clamp01(double value) => value < 0 ? 0 : value > 1 ? 1 : value;
    }
}
