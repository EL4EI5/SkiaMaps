using System;
using System.Runtime.CompilerServices;
using SkiaSharp;

namespace SkiaMaps.Shapefiles
{
    /// <summary>
    /// Iterative Douglas-Peucker polyline / polygon ring simplification working on
    /// Web-Mercator world points. Tolerances are expressed in world metres.
    /// </summary>
    public static class DouglasPeucker
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double PerpendicularDistanceSq(SKPoint p, SKPoint a, SKPoint b)
        {
            double dx = (double)b.X - a.X;
            double dy = (double)b.Y - a.Y;

            if (dx == 0 && dy == 0)
            {
                dx = (double)p.X - a.X;
                dy = (double)p.Y - a.Y;
                return dx * dx + dy * dy;
            }

            double t = (((double)p.X - a.X) * dx + ((double)p.Y - a.Y) * dy) / (dx * dx + dy * dy);

            double ex, ey;
            if (t < 0)
            {
                ex = (double)p.X - a.X;
                ey = (double)p.Y - a.Y;
            }
            else if (t > 1)
            {
                ex = (double)p.X - b.X;
                ey = (double)p.Y - b.Y;
            }
            else
            {
                ex = (double)p.X - (a.X + t * dx);
                ey = (double)p.Y - (a.Y + t * dy);
            }

            return ex * ex + ey * ey;
        }

        /// <summary>
        /// Returns a simplified copy of <paramref name="points"/> whose maximum deviation from the
        /// original polyline is at most <paramref name="tolerance"/>. Endpoints are always preserved.
        /// The input array is never modified; if no points can be removed the input array is returned as-is.
        /// </summary>
        public static SKPoint[] Simplify(SKPoint[] points, double tolerance)
        {
            if (points == null) return Array.Empty<SKPoint>();
            int count = points.Length;
            if (count < 3 || tolerance <= 0) return points;

            double tolSq = tolerance * tolerance;
            var keep = new bool[count];
            keep[0] = true;
            keep[count - 1] = true;

            // Each split pushes two segments; at most (count - 2) splits happen, so count * 2 ints is enough.
            var stack = new int[count * 2];
            int sp = 0;
            stack[sp++] = 0;
            stack[sp++] = count - 1;

            while (sp >= 2)
            {
                int end = stack[--sp];
                int start = stack[--sp];
                if (end - start < 2) continue;

                double maxDist = 0;
                int index = -1;
                SKPoint a = points[start];
                SKPoint b = points[end];

                for (int i = start + 1; i < end; i++)
                {
                    double d = PerpendicularDistanceSq(points[i], a, b);
                    if (d > maxDist)
                    {
                        maxDist = d;
                        index = i;
                    }
                }

                if (index >= 0 && maxDist > tolSq)
                {
                    keep[index] = true;
                    stack[sp++] = start;
                    stack[sp++] = index;
                    stack[sp++] = index;
                    stack[sp++] = end;
                }
            }

            int kept = 0;
            for (int i = 0; i < count; i++) if (keep[i]) kept++;
            if (kept >= count) return points;

            var result = new SKPoint[kept];
            int k = 0;
            for (int i = 0; i < count; i++)
                if (keep[i]) result[k++] = points[i];
            return result;
        }
    }
}
