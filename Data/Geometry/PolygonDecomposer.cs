/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;

namespace grbl_burn_em.Data.Geometry
{
    /// <summary>
    /// Computational geometry utilities for NFP nesting:
    /// polygon cleaning, hole bridging, ear-clipping triangulation,
    /// Hertel-Mehlhorn convex decomposition, and exact O(p+q) convex Minkowski sums.
    /// </summary>
    public static class PolygonDecomposer
    {
        public static double Cross(PointD o, PointD a, PointD b)
        {
            return (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        }

        public static double SignedArea(IReadOnlyList<PointD> pts)
        {
            int n = pts.Count;
            if (n < 3) return 0.0;
            double sum = 0.0;
            for (int i = 0; i < n; i++)
            {
                var p = pts[i];
                var q = pts[(i + 1) % n];
                sum += p.X * q.Y - q.X * p.Y;
            }
            return 0.5 * sum;
        }

        public static List<PointD> EnsureCCW(IReadOnlyList<PointD> pts)
        {
            var res = new List<PointD>(pts);
            if (SignedArea(res) < 0) res.Reverse();
            return res;
        }

        public static List<PointD> EnsureCW(IReadOnlyList<PointD> pts)
        {
            var res = new List<PointD>(pts);
            if (SignedArea(res) > 0) res.Reverse();
            return res;
        }

        /// <summary>
        /// Removes duplicate vertices and nearly-collinear vertices, and simplifies overly dense curves.
        /// </summary>
        public static List<PointD> CleanPolygon(IReadOnlyList<PointD> pts, double eps = 1e-5, int simplifyThreshold = 48)
        {
            if (pts.Count < 3) return new List<PointD>(pts);

            var dedup = new List<PointD>(pts.Count);
            foreach (var p in pts)
            {
                if (dedup.Count == 0 || p.DistanceTo(dedup[^1]) > eps)
                {
                    dedup.Add(p);
                }
            }
            if (dedup.Count > 1 && dedup[0].DistanceTo(dedup[^1]) <= eps)
            {
                dedup.RemoveAt(dedup.Count - 1);
            }

            if (dedup.Count < 3) return dedup;

            // Remove collinear vertices
            var clean = RemoveCollinearVertices(dedup, eps);

            // Gentle simplification for high-vertex-count shapes (e.g., dense Beziers/circles)
            if (clean.Count > simplifyThreshold)
            {
                clean = SimplifyClosedPolygon(clean, 0.1);
                clean = RemoveCollinearVertices(clean, eps);
            }

            return clean.Count >= 3 ? clean : dedup;
        }

        private static List<PointD> RemoveCollinearVertices(List<PointD> pts, double eps)
        {
            var cur = new List<PointD>(pts);
            bool removed;
            do
            {
                removed = false;
                if (cur.Count <= 3) break;
                var next = new List<PointD>(cur.Count);
                int n = cur.Count;
                for (int i = 0; i < n; i++)
                {
                    var prev = cur[(i - 1 + n) % n];
                    var p = cur[i];
                    var nxt = cur[(i + 1) % n];
                    double segLen = prev.DistanceTo(nxt);
                    if (segLen <= eps)
                    {
                        removed = true;
                        continue;
                    }
                    double area2 = Math.Abs(Cross(prev, p, nxt));
                    double height = area2 / segLen;
                    // Also check backtrack (180-deg spike)
                    double dot = (p.X - prev.X) * (nxt.X - p.X) + (p.Y - prev.Y) * (nxt.Y - p.Y);
                    if (height <= eps && dot >= 0)
                    {
                        removed = true;
                        continue;
                    }
                    next.Add(p);
                }
                if (next.Count < 3) break;
                cur = next;
            } while (removed);

            return cur;
        }

        private static List<PointD> SimplifyClosedPolygon(List<PointD> pts, double tolerance)
        {
            if (pts.Count <= 6) return new List<PointD>(pts);
            int split = pts.Count / 2;
            var chain1 = pts.GetRange(0, split + 1);
            var chain2 = new List<PointD>(pts.Count - split + 1);
            chain2.AddRange(pts.GetRange(split, pts.Count - split));
            chain2.Add(pts[0]);

            var s1 = DouglasPeucker(chain1, tolerance);
            var s2 = DouglasPeucker(chain2, tolerance);

            var res = new List<PointD>(s1.Count + s2.Count);
            res.AddRange(s1.GetRange(0, s1.Count - 1));
            res.AddRange(s2.GetRange(0, s2.Count - 1));
            return res.Count >= 3 ? res : pts;
        }

        private static List<PointD> DouglasPeucker(List<PointD> pts, double tol)
        {
            if (pts.Count < 3) return new List<PointD>(pts);
            int index = -1;
            double maxDist = 0.0;
            var a = pts[0];
            var b = pts[^1];
            for (int i = 1; i < pts.Count - 1; i++)
            {
                double d = GeometryHelpers.DistancePointToSegment(pts[i], a, b);
                if (d > maxDist)
                {
                    maxDist = d;
                    index = i;
                }
            }

            if (maxDist > tol && index > 0)
            {
                var left = DouglasPeucker(pts.GetRange(0, index + 1), tol);
                var right = DouglasPeucker(pts.GetRange(index, pts.Count - index), tol);
                var res = new List<PointD>(left.Count + right.Count - 1);
                res.AddRange(left.GetRange(0, left.Count - 1));
                res.AddRange(right);
                return res;
            }
            return new List<PointD> { a, b };
        }

        public static bool IsConvex(IReadOnlyList<PointD> ccwPoly, double eps = -1e-7)
        {
            int n = ccwPoly.Count;
            if (n < 3) return false;
            for (int i = 0; i < n; i++)
            {
                var a = ccwPoly[i];
                var b = ccwPoly[(i + 1) % n];
                var c = ccwPoly[(i + 2) % n];
                if (Cross(a, b, c) < eps) return false;
            }
            return true;
        }

        /// <summary>
        /// Bridges CW holes into a CCW outer polygon using Eberly's mutually-visible vertex method,
        /// producing a single simple (possibly weakly simple along bridge edges) CCW polygon.
        /// </summary>
        public static List<PointD> MergeHoles(IReadOnlyList<PointD> outerCCW, IReadOnlyList<List<PointD>> holesCW)
        {
            var outer = new List<PointD>(outerCCW);
            if (holesCW.Count == 0) return outer;

            // Sort holes by their rightmost X descending
            var sortedHoles = new List<(List<PointD> Pts, int MaxIdx, double MaxX)>();
            foreach (var h in holesCW)
            {
                if (h.Count < 3) continue;
                var cw = EnsureCW(h);
                int maxIdx = 0;
                for (int i = 1; i < cw.Count; i++)
                {
                    if (cw[i].X > cw[maxIdx].X || (cw[i].X == cw[maxIdx].X && cw[i].Y < cw[maxIdx].Y))
                        maxIdx = i;
                }
                sortedHoles.Add((cw, maxIdx, cw[maxIdx].X));
            }
            sortedHoles.Sort((a, b) => b.MaxX.CompareTo(a.MaxX));

            foreach (var holeInfo in sortedHoles)
            {
                var hole = holeInfo.Pts;
                var m = hole[holeInfo.MaxIdx];

                // Cast horizontal ray +X from m to find closest intersection point on outer edges
                double bestT = double.MaxValue;
                int hitEdgeIdx = -1;
                PointD hitPoint = default;
                int n = outer.Count;

                for (int i = 0; i < n; i++)
                {
                    var p1 = outer[i];
                    var p2 = outer[(i + 1) % n];
                    // Edge intersects horizontal line y = m.Y from left to right (outer is CCW, so interior is on the left)
                    if ((p1.Y <= m.Y && p2.Y > m.Y) || (p2.Y <= m.Y && p1.Y > m.Y) ||
                        (Math.Abs(p1.Y - m.Y) < 1e-9 && p1.X >= m.X) || (Math.Abs(p2.Y - m.Y) < 1e-9 && p2.X >= m.X))
                    {
                        double dy = p2.Y - p1.Y;
                        double ix;
                        if (Math.Abs(dy) < 1e-12)
                        {
                            ix = Math.Min(p1.X, p2.X);
                        }
                        else
                        {
                            double u = (m.Y - p1.Y) / dy;
                            if (u < -1e-9 || u > 1.0 + 1e-9) continue;
                            ix = p1.X + Math.Clamp(u, 0.0, 1.0) * (p2.X - p1.X);
                        }

                        double dist = ix - m.X;
                        if (dist >= -1e-9 && dist < bestT)
                        {
                            bestT = dist;
                            hitEdgeIdx = i;
                            hitPoint = new PointD(ix, m.Y);
                        }
                    }
                }

                if (hitEdgeIdx < 0)
                {
                    // Fallback: nearest outer vertex to the right
                    double bestDist = double.MaxValue;
                    for (int i = 0; i < n; i++)
                    {
                        double d = outer[i].DistanceTo(m);
                        if (d < bestDist)
                        {
                            bestDist = d;
                            hitEdgeIdx = i;
                        }
                    }
                }

                if (hitEdgeIdx < 0) continue;

                // Pick visible endpoint p of hit edge (the one with larger X, or closer)
                var e1 = outer[hitEdgeIdx];
                var e2 = outer[(hitEdgeIdx + 1) % n];
                int pIdx = (e1.X >= e2.X) ? hitEdgeIdx : (hitEdgeIdx + 1) % n;
                var pVert = outer[pIdx];

                // Check if any reflex vertex of outer lies inside triangle (m, hitPoint, pVert)
                double minAngleDist = double.MaxValue;
                int visibleIdx = pIdx;
                for (int i = 0; i < n; i++)
                {
                    if (i == pIdx) continue;
                    var v = outer[i];
                    if (v.X >= m.X - 1e-9 && PointInTriangleInclusive(v, m, hitPoint, pVert))
                    {
                        double dx = v.X - m.X;
                        double dy = Math.Abs(v.Y - m.Y);
                        double angle = Math.Atan2(dy, Math.Max(1e-9, dx));
                        double d = v.DistanceTo(m);
                        double score = angle * 1000.0 + d;
                        if (score < minAngleDist)
                        {
                            minAngleDist = score;
                            visibleIdx = i;
                        }
                    }
                }

                // Splice hole into outer at visibleIdx -> hole[maxIdx..maxIdx] -> visibleIdx
                var merged = new List<PointD>(n + hole.Count + 2);
                for (int i = 0; i <= visibleIdx; i++) merged.Add(outer[i]);
                for (int k = 0; k <= hole.Count; k++) merged.Add(hole[(holeInfo.MaxIdx + k) % hole.Count]);
                merged.Add(outer[visibleIdx]);
                for (int i = visibleIdx + 1; i < n; i++) merged.Add(outer[i]);

                outer = merged;
            }

            return outer;
        }

        /// <summary>
        /// Decomposes a potentially non-convex polygon (with optional holes) into convex CCW pieces
        /// using Ear-Clipping triangulation followed by Hertel-Mehlhorn convex polygon merging.
        /// </summary>
        public static List<List<PointD>> DecomposeToConvex(IReadOnlyList<PointD> outerPoints, IReadOnlyList<List<PointD>>? holes = null)
        {
            var cleanedOuter = EnsureCCW(CleanPolygon(outerPoints));
            if (cleanedOuter.Count < 3) return new List<List<PointD>>();

            var cleanHoles = new List<List<PointD>>();
            if (holes != null)
            {
                foreach (var h in holes)
                {
                    var ch = CleanPolygon(h);
                    if (ch.Count >= 3 && Math.Abs(SignedArea(ch)) > 1e-5)
                    {
                        cleanHoles.Add(EnsureCW(ch));
                    }
                }
            }

            if (cleanHoles.Count == 0 && IsConvex(cleanedOuter))
            {
                return new List<List<PointD>> { cleanedOuter };
            }

            var workPoly = cleanHoles.Count > 0 ? MergeHoles(cleanedOuter, cleanHoles) : cleanedOuter;

            // Triangulate via ear clipping
            var triangles = EarClipTriangulate(workPoly);
            if (triangles.Count == 0)
            {
                // Graceful fallback to convex hull
                var hull = EnsureCCW(GeometryHelpers.GetConvexHull(cleanedOuter));
                return hull.Count >= 3 ? new List<List<PointD>> { hull } : new List<List<PointD>>();
            }

            // Merge triangles via Hertel-Mehlhorn
            return MergeConvexPolygons(triangles);
        }

        private static List<List<PointD>> EarClipTriangulate(List<PointD> poly)
        {
            var result = new List<List<PointD>>();
            var verts = new List<PointD>(poly);

            // Clean consecutive identical vertices formed during bridging
            for (int i = verts.Count - 1; i >= 0 && verts.Count > 3; i--)
            {
                int prev = (i - 1 + verts.Count) % verts.Count;
                if (verts[i].DistanceTo(verts[prev]) <= 1e-7)
                {
                    verts.RemoveAt(i);
                }
            }

            int guard = 0;
            int maxIterations = verts.Count * verts.Count + 32;
            while (verts.Count > 3 && guard++ < maxIterations)
            {
                int n = verts.Count;
                int earIdx = -1;

                // Pass 1: Strict ear (cross > 1e-7 and no vertex strictly inside)
                for (int i = 0; i < n; i++)
                {
                    int prev = (i - 1 + n) % n;
                    int next = (i + 1) % n;
                    if (IsValidEar(verts, prev, i, next, 1e-7))
                    {
                        earIdx = i;
                        break;
                    }
                }

                // Pass 2: Allow degenerate collinear ear (cross >= -1e-6) if stalled
                if (earIdx < 0)
                {
                    for (int i = 0; i < n; i++)
                    {
                        int prev = (i - 1 + n) % n;
                        int next = (i + 1) % n;
                        if (Cross(verts[prev], verts[i], verts[next]) >= -1e-6 &&
                            IsValidEar(verts, prev, i, next, -1e-6))
                        {
                            earIdx = i;
                            break;
                        }
                    }
                }

                // Pass 3: Bridge recovery fallback - clip smallest convex vertex
                if (earIdx < 0)
                {
                    double bestCross = double.MaxValue;
                    for (int i = 0; i < n; i++)
                    {
                        int prev = (i - 1 + n) % n;
                        int next = (i + 1) % n;
                        double c = Cross(verts[prev], verts[i], verts[next]);
                        if (c > 0 && c < bestCross)
                        {
                            bestCross = c;
                            earIdx = i;
                        }
                    }
                }

                if (earIdx < 0) break;

                int pIdx = (earIdx - 1 + n) % n;
                int nIdx = (earIdx + 1) % n;
                var tri = new List<PointD> { verts[pIdx], verts[earIdx], verts[nIdx] };
                if (Math.Abs(SignedArea(tri)) > 1e-6)
                {
                    result.Add(EnsureCCW(tri));
                }
                verts.RemoveAt(earIdx);
            }

            if (verts.Count == 3 && Math.Abs(SignedArea(verts)) > 1e-6)
            {
                result.Add(EnsureCCW(verts));
            }
            else if (verts.Count > 3)
            {
                // Partial failure fallback
                var hull = EnsureCCW(GeometryHelpers.GetConvexHull(verts));
                if (hull.Count >= 3 && Math.Abs(SignedArea(hull)) > 1e-6)
                    result.Add(hull);
            }

            return result;
        }

        private static bool IsValidEar(List<PointD> verts, int prev, int curr, int next, double minCross)
        {
            var a = verts[prev];
            var b = verts[curr];
            var c = verts[next];
            if (Cross(a, b, c) <= minCross) return false;

            int n = verts.Count;
            for (int i = 0; i < n; i++)
            {
                if (i == prev || i == curr || i == next) continue;
                var p = verts[i];
                // Skip vertices coincident with bridge endpoints
                if (p.DistanceTo(a) < 1e-7 || p.DistanceTo(b) < 1e-7 || p.DistanceTo(c) < 1e-7) continue;
                if (PointInTriangleInclusive(p, a, b, c)) return false;
            }
            return true;
        }

        private static bool PointInTriangleInclusive(PointD p, PointD a, PointD b, PointD c)
        {
            double c1 = Cross(a, b, p);
            double c2 = Cross(b, c, p);
            double c3 = Cross(c, a, p);
            const double eps = -1e-7;
            return c1 >= eps && c2 >= eps && c3 >= eps;
        }

        /// <summary>
        /// Hertel-Mehlhorn convex merging: greedily merges adjacent CCW convex polygons along shared
        /// diagonals while maintaining convexity of both newly exposed corners.
        /// </summary>
        private static List<List<PointD>> MergeConvexPolygons(List<List<PointD>> pieces)
        {
            var polys = new List<List<PointD>>(pieces.Count);
            foreach (var p in pieces)
            {
                polys.Add(EnsureCCW(p));
            }

            bool mergedAny;
            do
            {
                mergedAny = false;
                for (int i = 0; i < polys.Count && !mergedAny; i++)
                {
                    var pA = polys[i];
                    int nA = pA.Count;
                    for (int j = i + 1; j < polys.Count && !mergedAny; j++)
                    {
                        var pB = polys[j];
                        int nB = pB.Count;

                        for (int ea = 0; ea < nA && !mergedAny; ea++)
                        {
                            var a0 = pA[ea];
                            var a1 = pA[(ea + 1) % nA];

                            for (int eb = 0; eb < nB; eb++)
                            {
                                var b0 = pB[eb];
                                var b1 = pB[(eb + 1) % nB];

                                // Shared internal edge in opposite directions: (a0 -> a1) == (b1 -> b0)
                                if (a0.DistanceTo(b1) <= 1e-5 && a1.DistanceTo(b0) <= 1e-5)
                                {
                                    // Adjacent vertices across the merge boundary
                                    var aPrev = pA[(ea - 1 + nA) % nA];
                                    var aNext = pA[(ea + 2) % nA];
                                    var bPrev = pB[(eb - 1 + nB) % nB];
                                    var bNext = pB[(eb + 2) % nB];

                                    // Check convexity at a0 (= b1) and a1 (= b0)
                                    // At a0: edge coming in is aPrev -> a0, edge going out is b1 -> bNext
                                    if (Cross(aPrev, a0, bNext) >= -1e-6 &&
                                        Cross(bPrev, a1, aNext) >= -1e-6)
                                    {
                                        var combined = new List<PointD>(nA + nB - 2);
                                        // Walk A from (ea + 1) (= a1) around to ea (= a0)
                                        for (int k = 1; k <= nA; k++)
                                        {
                                            combined.Add(pA[(ea + k) % nA]);
                                        }
                                        // Walk B from (eb + 2) around to (eb - 1), skipping b0==a1 and b1==a0
                                        for (int k = 2; k < nB; k++)
                                        {
                                            combined.Add(pB[(eb + k) % nB]);
                                        }

                                        var cleaned = CleanPolygon(EnsureCCW(combined), 1e-5, int.MaxValue);
                                        if (cleaned.Count >= 3 && IsConvex(cleaned, -1e-6))
                                        {
                                            polys[i] = cleaned;
                                            polys.RemoveAt(j);
                                            mergedAny = true;
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            } while (mergedAny);

            return polys;
        }

        public static List<PointD> NegatePolygon(IReadOnlyList<PointD> ccwPoly)
        {
            var res = new List<PointD>(ccwPoly.Count);
            for (int i = 0; i < ccwPoly.Count; i++)
            {
                res.Add(new PointD(-ccwPoly[i].X, -ccwPoly[i].Y));
            }
            return res;
        }

        /// <summary>
        /// Exact O(p + q) Minkowski sum of two CCW convex polygons.
        /// Standard edge-merge algorithm starting at the lowest-Y (tiebreak lowest-X) vertex of each polygon.
        /// </summary>
        public static List<PointD> ComputeConvexMinkowskiSum(IReadOnlyList<PointD> polyA, IReadOnlyList<PointD> polyB)
        {
            int nA = polyA.Count;
            int nB = polyB.Count;
            if (nA < 3 || nB < 3) return new List<PointD>();

            int startA = FindLowestVertexIndex(polyA);
            int startB = FindLowestVertexIndex(polyB);

            var result = new List<PointD>(nA + nB);
            int i = 0, j = 0;

            while (i < nA || j < nB)
            {
                var pA = polyA[(startA + i) % nA];
                var pB = polyB[(startB + j) % nB];
                result.Add(new PointD(pA.X + pB.X, pA.Y + pB.Y));

                if (i == nA)
                {
                    j++;
                    continue;
                }
                if (j == nB)
                {
                    i++;
                    continue;
                }

                var nextA = polyA[(startA + i + 1) % nA];
                var nextB = polyB[(startB + j + 1) % nB];
                double eAx = nextA.X - pA.X;
                double eAy = nextA.Y - pA.Y;
                double eBx = nextB.X - pB.X;
                double eBy = nextB.Y - pB.Y;

                double cross = eAx * eBy - eAy * eBx;
                if (cross > 1e-9)
                {
                    i++;
                }
                else if (cross < -1e-9)
                {
                    j++;
                }
                else
                {
                    i++;
                    j++;
                }
            }

            return RemoveCollinearVertices(result, 1e-6);
        }

        private static int FindLowestVertexIndex(IReadOnlyList<PointD> poly)
        {
            int best = 0;
            for (int i = 1; i < poly.Count; i++)
            {
                if (poly[i].Y < poly[best].Y - 1e-12 ||
                    (Math.Abs(poly[i].Y - poly[best].Y) <= 1e-12 && poly[i].X < poly[best].X))
                {
                    best = i;
                }
            }
            return best;
        }

        /// <summary>
        /// Creates a circumscribed regular CCW polygon with apothem == radius,
        /// so Minkowski-summing with an NFP guarantees >= radius Euclidean clearance everywhere.
        /// </summary>
        public static List<PointD> CreateSpacingDisk(double radius, int sides = 12)
        {
            if (sides < 6) sides = 6;
            double vertexR = radius / Math.Cos(Math.PI / sides);
            var disk = new List<PointD>(sides);
            for (int k = 0; k < sides; k++)
            {
                double ang = (k + 0.5) * 2.0 * Math.PI / sides;
                disk.Add(new PointD(vertexR * Math.Cos(ang), vertexR * Math.Sin(ang)));
            }
            return disk;
        }

        public static List<PointD> RotatePolygon(IReadOnlyList<PointD> pts, double angleDeg)
        {
            if (Math.Abs(angleDeg) < 1e-9) return new List<PointD>(pts);
            double rad = angleDeg * Math.PI / 180.0;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            var res = new List<PointD>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                var p = pts[i];
                res.Add(new PointD(p.X * cos - p.Y * sin, p.X * sin + p.Y * cos));
            }
            return res;
        }

        /// <summary>
        /// Conservatively simplifies high-vertex-count polygons down to at most maxVertices
        /// and returns the required outward radial safetyInflation so that
        /// originalCCW is strictly contained within simplified ⊕ D(safetyInflation).
        /// Polygons already <= maxVertices return safetyInflation == 0.
        /// </summary>
        public static List<PointD> SimplifyConservativeForNesting(
            IReadOnlyList<PointD> originalCCW,
            int maxVertices,
            out double safetyInflation)
        {
            var cleanOrig = EnsureCCW(CleanPolygon(originalCCW, 1e-5, int.MaxValue));
            if (cleanOrig.Count <= maxVertices)
            {
                safetyInflation = 0.0;
                return cleanOrig;
            }

            List<PointD> bestSimp = cleanOrig;
            double[] tolerances = { 0.15, 0.3, 0.6, 1.0, 1.5, 2.5, 4.0, 6.0, 10.0, 16.0 };
            foreach (double tol in tolerances)
            {
                var candidate = RemoveCollinearVertices(SimplifyClosedPolygon(cleanOrig, tol), 1e-4);
                if (candidate.Count >= 3 && candidate.Count < bestSimp.Count)
                {
                    bestSimp = EnsureCCW(candidate);
                    if (bestSimp.Count <= maxVertices) break;
                }
            }

            if (bestSimp.Count > maxVertices)
            {
                var hull = EnsureCCW(GeometryHelpers.GetConvexHull(cleanOrig));
                if (hull.Count >= 3)
                {
                    foreach (double tol in tolerances)
                    {
                        if (hull.Count <= maxVertices) break;
                        var sh = RemoveCollinearVertices(SimplifyClosedPolygon(hull, tol), 1e-4);
                        if (sh.Count >= 3) hull = EnsureCCW(sh);
                    }
                    bestSimp = hull;
                }
            }

            var simpPoly = new Polygon(bestSimp);
            double maxOutside = 0.0;
            int origN = cleanOrig.Count;
            int simpN = bestSimp.Count;

            void CheckSample(PointD sample)
            {
                if (GeometryHelpers.IsPointInOrOnPolygon(sample, simpPoly, 1e-6)) return;
                double minEdgeDist = double.MaxValue;
                for (int k = 0; k < simpN; k++)
                {
                    double d = GeometryHelpers.DistancePointToSegment(sample, bestSimp[k], bestSimp[(k + 1) % simpN]);
                    if (d < minEdgeDist) minEdgeDist = d;
                }
                if (minEdgeDist < double.MaxValue && minEdgeDist > maxOutside)
                {
                    maxOutside = minEdgeDist;
                }
            }

            for (int i = 0; i < origN; i++)
            {
                var a = cleanOrig[i];
                var b = cleanOrig[(i + 1) % origN];
                CheckSample(a);
                if (a.DistanceTo(b) > 1.0)
                {
                    CheckSample(new PointD(0.5 * (a.X + b.X), 0.5 * (a.Y + b.Y)));
                }
            }

            safetyInflation = maxOutside > 0 ? maxOutside + 0.05 : 0.02;
            return bestSimp;
        }

        /// <summary>
        /// Greedily merges nearby convex pieces into their combined convex hull (a strict superset)
        /// until piece count <= maxPieces, choosing merges with minimum wasted hull area.
        /// </summary>
        public static List<List<PointD>> ReduceConvexPiecesConservative(List<List<PointD>> pieces, int maxPieces = 12)
        {
            if (pieces.Count <= maxPieces) return pieces;

            var items = new List<(List<PointD> Pts, double MinX, double MinY, double MaxX, double MaxY, double Area)>(pieces.Count);
            foreach (var p in pieces)
            {
                if (p.Count < 3) continue;
                var ccw = EnsureCCW(p);
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;
                for (int i = 0; i < ccw.Count; i++)
                {
                    if (ccw[i].X < minX) minX = ccw[i].X;
                    if (ccw[i].Y < minY) minY = ccw[i].Y;
                    if (ccw[i].X > maxX) maxX = ccw[i].X;
                    if (ccw[i].Y > maxY) maxY = ccw[i].Y;
                }
                items.Add((ccw, minX, minY, maxX, maxY, Math.Abs(SignedArea(ccw))));
            }

            while (items.Count > maxPieces)
            {
                int bestI = 0, bestJ = 1;
                double bestCost = double.MaxValue;
                List<PointD>? bestHull = null;
                double bestArea = 0;

                int n = items.Count;
                for (int i = 0; i < n; i++)
                {
                    var a = items[i];
                    // If many pieces exist, shortlist up to 8 closest neighbors by AABB gap to keep reduction < 5 ms
                    IEnumerable<int> neighborIndices;
                    if (n > 32)
                    {
                        var ranked = new List<(int Idx, double GapSq)>(n - i - 1);
                        for (int j = i + 1; j < n; j++)
                        {
                            var b = items[j];
                            double dx = Math.Max(0, Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX));
                            double dy = Math.Max(0, Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY));
                            ranked.Add((j, dx * dx + dy * dy));
                        }
                        ranked.Sort((x, y) => x.GapSq.CompareTo(y.GapSq));
                        neighborIndices = ranked.Count > 8
                            ? GetFirstN(ranked, 8)
                            : GetFirstN(ranked, ranked.Count);
                    }
                    else
                    {
                        neighborIndices = GetRangeIndices(i + 1, n);
                    }

                    foreach (int j in neighborIndices)
                    {
                        var b = items[j];
                        double combinedBoxArea =
                            (Math.Max(a.MaxX, b.MaxX) - Math.Min(a.MinX, b.MinX)) *
                            (Math.Max(a.MaxY, b.MaxY) - Math.Min(a.MinY, b.MinY));
                        double lowerBoundCost = combinedBoxArea - (a.Area + b.Area);
                        if (lowerBoundCost * 0.25 > bestCost && bestHull != null)
                        {
                            // Exact hull could still be tighter (e.g. diagonal triangles), only skip huge jumps
                            if (Math.Max(0, Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX)) +
                                Math.Max(0, Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY)) > 50.0)
                                continue;
                        }

                        var unionPts = new List<PointD>(a.Pts.Count + b.Pts.Count);
                        unionPts.AddRange(a.Pts);
                        unionPts.AddRange(b.Pts);
                        var hull = EnsureCCW(GeometryHelpers.GetConvexHull(unionPts));
                        if (hull.Count < 3) continue;

                        double area = Math.Abs(SignedArea(hull));
                        double cost = area - (a.Area + b.Area);
                        if (cost < bestCost)
                        {
                            bestCost = cost;
                            bestI = i;
                            bestJ = j;
                            bestHull = hull;
                            bestArea = area;
                        }
                    }
                }

                if (bestHull == null) break;

                double hMinX = double.MaxValue, hMinY = double.MaxValue;
                double hMaxX = double.MinValue, hMaxY = double.MinValue;
                for (int k = 0; k < bestHull.Count; k++)
                {
                    if (bestHull[k].X < hMinX) hMinX = bestHull[k].X;
                    if (bestHull[k].Y < hMinY) hMinY = bestHull[k].Y;
                    if (bestHull[k].X > hMaxX) hMaxX = bestHull[k].X;
                    if (bestHull[k].Y > hMaxY) hMaxY = bestHull[k].Y;
                }

                items[bestI] = (bestHull, hMinX, hMinY, hMaxX, hMaxY, bestArea);
                items.RemoveAt(bestJ);
            }

            var result = new List<List<PointD>>(items.Count);
            foreach (var it in items) result.Add(it.Pts);
            return result;
        }

        private static IEnumerable<int> GetFirstN(List<(int Idx, double GapSq)> list, int count)
        {
            for (int k = 0; k < count; k++) yield return list[k].Idx;
        }

        private static IEnumerable<int> GetRangeIndices(int start, int endExclusive)
        {
            for (int k = start; k < endExclusive; k++) yield return k;
        }
    }
}
