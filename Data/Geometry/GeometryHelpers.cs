/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;

namespace grbl_burn_em.Data.Geometry
{
    public static class GeometryHelpers
    {
        public static bool BoundsIntersect(PolygonBounds a, PolygonBounds b, double eps = 1e-6)
        {
            return a.MinX < b.MaxX - eps &&
                   a.MaxX > b.MinX + eps &&
                   a.MinY < b.MaxY - eps &&
                   a.MaxY > b.MinY + eps;
        }

        public static bool IsPointOnSegment(PointD p, PointD a, PointD b, double eps = 1e-6)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double lenSq = dx * dx + dy * dy;
            if (lenSq <= eps * eps)
            {
                double pdx = p.X - a.X;
                double pdy = p.Y - a.Y;
                return pdx * pdx + pdy * pdy <= eps * eps;
            }

            double t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq;
            if (t < -eps || t > 1.0 + eps) return false;
            t = Math.Clamp(t, 0.0, 1.0);
            double projX = a.X + t * dx;
            double projY = a.Y + t * dy;
            double distSq = (p.X - projX) * (p.X - projX) + (p.Y - projY) * (p.Y - projY);
            return distSq <= eps * eps;
        }

        public static bool IsPointInPolygon(PointD point, Polygon polygon)
        {
            var points = polygon.Points;
            int n = points.Count;
            if (n < 3) return false;

            // Strict interior check: boundary contact (within 1e-6) is NOT considered inside
            for (int i = 0; i < n; i++)
            {
                if (IsPointOnSegment(point, points[i], points[(i + 1) % n], 1e-6))
                    return false;
            }

            bool inside = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = points[i].X, yi = points[i].Y;
                double xj = points[j].X, yj = points[j].Y;

                bool intersect = ((yi > point.Y) != (yj > point.Y)) &&
                                 (point.X < (xj - xi) * (point.Y - yi) / (yj - yi) + xi);
                if (intersect) inside = !inside;
            }
            return inside;
        }

        private static double Orient(PointD a, PointD b, PointD c)
        {
            return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        }

        public static bool DoSegmentsIntersect(PointD p1, PointD p2, PointD p3, PointD p4)
        {
            // Strict proper intersection test: shared endpoints or collinear touching do not count
            if (Math.Max(p1.X, p2.X) < Math.Min(p3.X, p4.X) - 1e-9 ||
                Math.Max(p3.X, p4.X) < Math.Min(p1.X, p2.X) - 1e-9 ||
                Math.Max(p1.Y, p2.Y) < Math.Min(p3.Y, p4.Y) - 1e-9 ||
                Math.Max(p3.Y, p4.Y) < Math.Min(p1.Y, p2.Y) - 1e-9)
                return false;

            const double eps = 1e-7;
            double lenA = Math.Max(1e-9, Math.Sqrt((p2.X - p1.X) * (p2.X - p1.X) + (p2.Y - p1.Y) * (p2.Y - p1.Y)));
            double lenB = Math.Max(1e-9, Math.Sqrt((p4.X - p3.X) * (p4.X - p3.X) + (p4.Y - p3.Y) * (p4.Y - p3.Y)));
            double tolA = eps * lenA;
            double tolB = eps * lenB;

            double o1 = Orient(p1, p2, p3);
            double o2 = Orient(p1, p2, p4);
            double o3 = Orient(p3, p4, p1);
            double o4 = Orient(p3, p4, p2);

            return ((o1 > tolA && o2 < -tolA) || (o1 < -tolA && o2 > tolA)) &&
                   ((o3 > tolB && o4 < -tolB) || (o3 < -tolB && o4 > tolB));
        }

        public static bool DoPolygonsIntersect(Polygon polyA, Polygon polyB)
        {
            // 1. Fast Fail: AABB (touching at boundary is allowed)
            if (!BoundsIntersect(polyA.Bounds, polyB.Bounds)) return false;

            // Composite Check A
            if (polyA.Children.Count > 0)
            {
               foreach(var child in polyA.Children)
               {
                   if (DoPolygonsIntersect(child, polyB)) return true;
               }
               if (polyA.Points.Count == 0) return false; // Composite Container only
            }

            // Composite Check B
            if (polyB.Children.Count > 0)
            {
               foreach(var child in polyB.Children)
               {
                   if (DoPolygonsIntersect(polyA, child)) return true;
               }
               if (polyB.Points.Count == 0) return false;
            }

            // If polyA has holes and polyB fits inside one of A's holes (touching hole boundary allowed), it doesn't intersect A
            if (polyA.Holes.Count > 0 && polyB.Points.Count > 0)
            {
                foreach (var hole in polyA.Holes)
                {
                    if (IsPolygonContainedIn(polyB, hole)) return false;
                }
            }

            if (polyB.Holes.Count > 0 && polyA.Points.Count > 0)
            {
                foreach (var hole in polyB.Holes)
                {
                    if (IsPolygonContainedIn(polyA, hole)) return false;
                }
            }

            return DoPolygonsEdgesOrVerticesOverlap(polyA, polyB);
        }

        public static bool IsPointInOrOnPolygon(PointD point, Polygon polygon, double eps = 1e-5)
        {
            var points = polygon.Points;
            int n = points.Count;
            if (n < 3) return false;

            for (int i = 0; i < n; i++)
            {
                if (IsPointOnSegment(point, points[i], points[(i + 1) % n], eps))
                    return true;
            }

            bool inside = false;
            for (int i = 0, j = n - 1; i < n; j = i++)
            {
                double xi = points[i].X, yi = points[i].Y;
                double xj = points[j].X, yj = points[j].Y;

                bool intersect = ((yi > point.Y) != (yj > point.Y)) &&
                                 (point.X < (xj - xi) * (point.Y - yi) / (yj - yi) + xi);
                if (intersect) inside = !inside;
            }
            return inside;
        }

        public static bool IsPolygonContainedIn(Polygon inner, Polygon container, double eps = 1e-4)
        {
            if (inner.Points.Count < 3 || container.Points.Count < 3) return false;

            if (inner.Bounds.MinX < container.Bounds.MinX - eps ||
                inner.Bounds.MaxX > container.Bounds.MaxX + eps ||
                inner.Bounds.MinY < container.Bounds.MinY - eps ||
                inner.Bounds.MaxY > container.Bounds.MaxY + eps)
            {
                return false;
            }

            int nIn = inner.Points.Count;
            for (int i = 0; i < nIn; i++)
            {
                var p = inner.Points[i];
                if (!IsPointInOrOnPolygon(p, container, eps)) return false;

                var mid = new PointD(
                    0.5 * (p.X + inner.Points[(i + 1) % nIn].X),
                    0.5 * (p.Y + inner.Points[(i + 1) % nIn].Y));
                if (!IsPointInOrOnPolygon(mid, container, eps)) return false;
            }

            int nCon = container.Points.Count;
            for (int i = 0; i < nCon; i++)
            {
                if (IsPointInPolygon(container.Points[i], inner)) return false;
            }

            for (int i = 0; i < nIn; i++)
            {
                var a1 = inner.Points[i];
                var a2 = inner.Points[(i + 1) % nIn];
                for (int j = 0; j < nCon; j++)
                {
                    if (DoSegmentsIntersect(a1, a2, container.Points[j], container.Points[(j + 1) % nCon]))
                        return false;
                }
            }

            return true;
        }

        private static bool DoPolygonsEdgesOrVerticesOverlap(Polygon polyA, Polygon polyB)
        {
            // Vertex inside check (strictly inside)
            foreach (var p in polyA.Points)
            {
                if (IsPointInPolygon(p, polyB)) return true;
            }
            foreach (var p in polyB.Points)
            {
                if (IsPointInPolygon(p, polyA)) return true;
            }

            // Edge midpoints inside check (handles identical or congruent edge-to-edge overlaps)
            int lenA = polyA.Points.Count;
            int lenB = polyB.Points.Count;
            for (int i = 0; i < lenA; i++)
            {
                var mid = new PointD(
                    0.5 * (polyA.Points[i].X + polyA.Points[(i + 1) % lenA].X),
                    0.5 * (polyA.Points[i].Y + polyA.Points[(i + 1) % lenA].Y));
                if (IsPointInPolygon(mid, polyB)) return true;
            }
            for (int j = 0; j < lenB; j++)
            {
                var mid = new PointD(
                    0.5 * (polyB.Points[j].X + polyB.Points[(j + 1) % lenB].X),
                    0.5 * (polyB.Points[j].Y + polyB.Points[(j + 1) % lenB].Y));
                if (IsPointInPolygon(mid, polyA)) return true;
            }

            // Edge proper intersection check
            for (int i = 0; i < lenA; i++)
            {
                var a1 = polyA.Points[i];
                var a2 = polyA.Points[(i + 1) % lenA];

                for (int j = 0; j < lenB; j++)
                {
                    var b1 = polyB.Points[j];
                    var b2 = polyB.Points[(j + 1) % lenB];

                    if (DoSegmentsIntersect(a1, a2, b1, b2)) return true;
                }
            }

            return false;
        }

        public static double DistancePointToSegment(PointD p, PointD a, PointD b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double lenSq = dx * dx + dy * dy;
            if (lenSq <= 1e-12) return p.DistanceTo(a);
            double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0.0, 1.0);
            double px = a.X + t * dx;
            double py = a.Y + t * dy;
            return Math.Sqrt((p.X - px) * (p.X - px) + (p.Y - py) * (p.Y - py));
        }

        public static double MinDistanceBetweenPolygons(Polygon polyA, Polygon polyB)
        {
            if (DoPolygonsIntersect(polyA, polyB)) return 0.0;

            double minDist = double.MaxValue;
            int nA = polyA.Points.Count;
            int nB = polyB.Points.Count;
            if (nA == 0 || nB == 0) return double.MaxValue;

            for (int i = 0; i < nA; i++)
            {
                var p = polyA.Points[i];
                for (int j = 0; j < nB; j++)
                {
                    double d = DistancePointToSegment(p, polyB.Points[j], polyB.Points[(j + 1) % nB]);
                    if (d < minDist) minDist = d;
                }
            }

            for (int j = 0; j < nB; j++)
            {
                var p = polyB.Points[j];
                for (int i = 0; i < nA; i++)
                {
                    double d = DistancePointToSegment(p, polyA.Points[i], polyA.Points[(i + 1) % nA]);
                    if (d < minDist) minDist = d;
                }
            }

            return minDist;
        }

        public static bool IsWithinSheet(Polygon poly, double sheetW, double sheetH, double eps = 1e-5)
        {
             return poly.Bounds.MinX >= -eps &&
                    poly.Bounds.MinY >= -eps &&
                    poly.Bounds.MaxX <= sheetW + eps &&
                    poly.Bounds.MaxY <= sheetH + eps;
        }

        public static List<PointD> GetConvexHull(List<PointD> points)
        {
            if (points.Count <= 2) return new List<PointD>(points);

            // Sort by X then Y
            var sorted = new List<PointD>(points);
            sorted.Sort((a, b) => a.X == b.X ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));

            // Lower Hull
            var lower = new List<PointD>();
            foreach (var p in sorted)
            {
                while (lower.Count >= 2 && !CrossProductSign(lower[lower.Count - 2], lower[lower.Count - 1], p))
                {
                    lower.RemoveAt(lower.Count - 1);
                }
                lower.Add(p);
            }

            // Upper Hull
            var upper = new List<PointD>();
            for (int i = sorted.Count - 1; i >= 0; i--)
            {
                var p = sorted[i];
                while (upper.Count >= 2 && !CrossProductSign(upper[upper.Count - 2], upper[upper.Count - 1], p))
                {
                    upper.RemoveAt(upper.Count - 1);
                }
                upper.Add(p);
            }

            // Concatenate (remove last point of each as they are duplicates of the start of the other)
            lower.RemoveAt(lower.Count - 1);
            upper.RemoveAt(upper.Count - 1);

            lower.AddRange(upper);
            return lower;
        }

        public static bool IsPolygonInside(Polygon inner, Polygon outer)
        {
            // 1. Bounds Check
            if (!BoundsIntersect(inner.Bounds, outer.Bounds)) return false; // Must intersect to be inside
            if (inner.Bounds.MinX < outer.Bounds.MinX || inner.Bounds.MaxX > outer.Bounds.MaxX ||
                inner.Bounds.MinY < outer.Bounds.MinY || inner.Bounds.MaxY > outer.Bounds.MaxY) return false;

            // 2. Check first point
            if (inner.Points.Count > 0)
            {
                if (!IsPointInPolygon(inner.Points[0], outer)) return false;
            }
            
            // 3. For robustness, maybe check all? 
            // For optimization requests ("very very slow"), checking one valid point is usually a sufficient heuristic 
            // for "Holes inside a Part". If one point is inside and bounds are inside, it's inside 
            // (assuming no self-intersections or crossing boundaries, which would be a collision anyway).
            return true;
        }

        private static bool CrossProductSign(PointD o, PointD a, PointD b)
        {
            return (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X) > 0;
        }
    }
}
