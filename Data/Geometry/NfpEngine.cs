/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace grbl_burn_em.Data.Geometry
{
    public enum GravityMode
    {
        BoundingBoxArea,
        StripLeft,
        StripBottom,
        CornerHug
    }

    /// <summary>
    /// Precomputed convex CCW polygon piece with AABB and outward unit half-plane normals
    /// for allocation-free containment and exact ray-slide distance queries.
    /// </summary>
    public sealed class ConvexPiece
    {
        public readonly PointD[] Vertices;
        public readonly double MinX;
        public readonly double MinY;
        public readonly double MaxX;
        public readonly double MaxY;

        private readonly double[] _nx;
        private readonly double[] _ny;
        private readonly double[] _d;

        public ConvexPiece(IReadOnlyList<PointD> ccwVertices)
        {
            int n = ccwVertices.Count;
            Vertices = new PointD[n];
            _nx = new double[n];
            _ny = new double[n];
            _d = new double[n];

            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;

            for (int i = 0; i < n; i++)
            {
                var p = ccwVertices[i];
                Vertices[i] = p;
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
            }

            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;

            for (int i = 0; i < n; i++)
            {
                var a = Vertices[i];
                var b = Vertices[(i + 1) % n];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                if (len > 1e-12)
                {
                    // For CCW winding, right-hand normal (dy, -dx) points strictly outward
                    _nx[i] = dy / len;
                    _ny[i] = -dx / len;
                }
                else
                {
                    _nx[i] = 0;
                    _ny[i] = 0;
                }
                _d[i] = _nx[i] * a.X + _ny[i] * a.Y;
            }
        }

        public bool ContainsStrictly(double lx, double ly, double eps = 1e-5)
        {
            if (lx <= MinX + eps || lx >= MaxX - eps || ly <= MinY + eps || ly >= MaxY - eps)
                return false;

            int n = _nx.Length;
            for (int i = 0; i < n; i++)
            {
                if (_nx[i] * lx + _ny[i] * ly - _d[i] >= -eps)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Computes the exact distance (t >= 0) that point (lx, ly) can slide in -X
        /// before entering the strict interior of this convex piece.
        /// Returns double.PositiveInfinity if the ray never enters strict interior.
        /// </summary>
        public double RaySlideLeftDistance(double lx, double ly, double eps = 1e-6)
        {
            if (ly <= MinY + eps || ly >= MaxY - eps || lx <= MinX + eps)
                return double.PositiveInfinity;

            double tEnter = double.NegativeInfinity;
            double tExit = double.PositiveInfinity;

            int n = _nx.Length;
            for (int i = 0; i < n; i++)
            {
                double nx = _nx[i];
                double ny = _ny[i];
                // Half-plane: nx*(lx - t) + ny*ly <= d  =>  (-nx)*t <= d - (nx*lx + ny*ly)
                double a = -nx;
                double b = _d[i] - (nx * lx + ny * ly);

                if (Math.Abs(a) <= 1e-12)
                {
                    if (b <= eps) return double.PositiveInfinity;
                }
                else if (a > 0)
                {
                    double val = b / a;
                    if (val < tExit) tExit = val;
                }
                else
                {
                    double val = b / a;
                    if (val > tEnter) tEnter = val;
                }
            }

            if (tEnter >= tExit - eps || tExit <= eps)
                return double.PositiveInfinity;

            return tEnter > 0 ? tEnter : 0.0;
        }

        /// <summary>
        /// Computes the exact distance (t >= 0) that point (lx, ly) can slide in -Y
        /// before entering the strict interior of this convex piece.
        /// Returns double.PositiveInfinity if the ray never enters strict interior.
        /// </summary>
        public double RaySlideDownDistance(double lx, double ly, double eps = 1e-6)
        {
            if (lx <= MinX + eps || lx >= MaxX - eps || ly <= MinY + eps)
                return double.PositiveInfinity;

            double tEnter = double.NegativeInfinity;
            double tExit = double.PositiveInfinity;

            int n = _nx.Length;
            for (int i = 0; i < n; i++)
            {
                double nx = _nx[i];
                double ny = _ny[i];
                // Half-plane: nx*lx + ny*(ly - t) <= d  =>  (-ny)*t <= d - (nx*lx + ny*ly)
                double a = -ny;
                double b = _d[i] - (nx * lx + ny * ly);

                if (Math.Abs(a) <= 1e-12)
                {
                    if (b <= eps) return double.PositiveInfinity;
                }
                else if (a > 0)
                {
                    double val = b / a;
                    if (val < tExit) tExit = val;
                }
                else
                {
                    double val = b / a;
                    if (val > tEnter) tEnter = val;
                }
            }

            if (tEnter >= tExit - eps || tExit <= eps)
                return double.PositiveInfinity;

            return tEnter > 0 ? tEnter : 0.0;
        }
    }

    public sealed class NfpData
    {
        public readonly ConvexPiece[] Pieces;
        public readonly double MinX;
        public readonly double MinY;
        public readonly double MaxX;
        public readonly double MaxY;

        public NfpData(ConvexPiece[] pieces)
        {
            Pieces = pieces;
            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            foreach (var p in pieces)
            {
                if (p.MinX < minX) minX = p.MinX;
                if (p.MinY < minY) minY = p.MinY;
                if (p.MaxX > maxX) maxX = p.MaxX;
                if (p.MaxY > maxY) maxY = p.MaxY;
            }
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;
        }
    }

    public sealed class PartVariant
    {
        public int ShapeId { get; init; }
        public int RotationIndex { get; init; }
        public double AngleDeg { get; init; }
        public Polygon LocalPolygon { get; init; } = default!;
        public List<ConvexPiece> SolidPieces { get; init; } = new List<ConvexPiece>();
        public List<ConvexPiece> NegatedPieces { get; init; } = new List<ConvexPiece>();
        public double MinX { get; init; }
        public double MinY { get; init; }
        public double MaxX { get; init; }
        public double MaxY { get; init; }
        public double Width => MaxX - MinX;
        public double Height => MaxY - MinY;
        public double Area { get; init; }
        public double SafetyInflation { get; init; }
    }

    public struct PlacedPart
    {
        public PartVariant Variant;
        public double X;
        public double Y;
        public int PartIndex;
    }

    /// <summary>
    /// Thread-safe cache for pairwise convex-decomposed Minkowski No-Fit Polygons (NFPs).
    /// Keyed by (ShapeA, RotA, ShapeB, RotB, SpacingKey).
    /// </summary>
    public sealed class NfpCache
    {
        private readonly ConcurrentDictionary<(int, int, int, int, long), NfpData> _cache = new();

        public NfpData GetOrCompute(PartVariant stationaryA, PartVariant movingB, double spacing)
        {
            double effectiveSpacing = spacing + stationaryA.SafetyInflation + movingB.SafetyInflation;
            long spacingKey = effectiveSpacing > 1e-6 ? (long)Math.Round(effectiveSpacing * 10000.0) : 0L;
            var key = (stationaryA.ShapeId, stationaryA.RotationIndex, movingB.ShapeId, movingB.RotationIndex, spacingKey);

            if (_cache.TryGetValue(key, out var existing))
                return existing;

            // Spacing & safety inflation are pre-dilated once per PartVariant via Minkowski associativity:
            // (A (+) D(rA + s)) (+) ((-B) (+) D(rB)) = A (+) (-B) (+) D(rA + rB + s)
            var pieces = new List<ConvexPiece>(stationaryA.SolidPieces.Count * movingB.NegatedPieces.Count);
            foreach (var pA in stationaryA.SolidPieces)
            {
                foreach (var pNegB in movingB.NegatedPieces)
                {
                    var sum = PolygonDecomposer.ComputeConvexMinkowskiSum(pA.Vertices, pNegB.Vertices);
                    if (sum.Count >= 3)
                    {
                        pieces.Add(new ConvexPiece(sum));
                    }
                }
            }

            var data = new NfpData(pieces.ToArray());
            return _cache.GetOrAdd(key, data);
        }
    }

    /// <summary>
    /// Exact NFP placement and multi-pass sliding compaction engine.
    /// </summary>
    public static class NfpEngine
    {
        private struct ActiveNfpPiece
        {
            public ConvexPiece Piece;
            public double OffX;
            public double OffY;
            public double MinX;
            public double MinY;
            public double MaxX;
            public double MaxY;
        }

        public static bool TryFindBestPlacement(
            PartVariant moving,
            IReadOnlyList<PlacedPart> placed,
            double sheetW,
            double sheetH,
            double margin,
            double spacing,
            GravityMode mode,
            double curMaxX,
            double curMaxY,
            NfpCache cache,
            out double bestX,
            out double bestY,
            out double bestScore,
            CancellationToken token = default,
            double scoreCutoff = double.MaxValue)
        {
            bestX = 0;
            bestY = 0;
            bestScore = double.MaxValue;
            if (token.IsCancellationRequested) return false;

            // Inner-Fit Polygon (IFP) for reference point (0,0) of moving
            double ifpMinX = margin - moving.MinX;
            double ifpMaxX = sheetW - margin - moving.MaxX;
            double ifpMinY = margin - moving.MinY;
            double ifpMaxY = sheetH - margin - moving.MaxY;

            if (ifpMinX > ifpMaxX + 1e-6 || ifpMinY > ifpMaxY + 1e-6)
                return false;

            if (ifpMaxX < ifpMinX) ifpMaxX = ifpMinX;
            if (ifpMaxY < ifpMinY) ifpMaxY = ifpMinY;

            // Empty sheet -> place directly at origin corner
            if (placed.Count == 0)
            {
                bestX = ifpMinX;
                bestY = ifpMinY;
                bestScore = ScorePosition(bestX, bestY, moving, mode, curMaxX, curMaxY);
                return true;
            }

            var active = CollectActivePieces(moving, placed, ifpMinX, ifpMaxX, ifpMinY, ifpMaxY, spacing, cache);

            // Fast path when no NFP piece overlaps IFP at all
            if (active.Count == 0)
            {
                bestX = ifpMinX;
                bestY = ifpMinY;
                bestScore = ScorePosition(bestX, bestY, moving, mode, curMaxX, curMaxY);
                return true;
            }

            // Collect deduplicated exact vertex/intersection candidates inside IFP
            var candidates = new List<PointD>(64 + active.Count * 8);
            var seenCandidates = new HashSet<(long, long)>(128 + active.Count * 8);

            static void AddCandidate(double cx, double cy, List<PointD> list, HashSet<(long, long)> seen)
            {
                var key = ((long)Math.Round(cx * 1000.0), (long)Math.Round(cy * 1000.0));
                if (seen.Add(key))
                {
                    list.Add(new PointD(cx, cy));
                }
            }

            // 1. IFP corners
            AddCandidate(ifpMinX, ifpMinY, candidates, seenCandidates);
            AddCandidate(ifpMaxX, ifpMinY, candidates, seenCandidates);
            AddCandidate(ifpMinX, ifpMaxY, candidates, seenCandidates);
            AddCandidate(ifpMaxX, ifpMaxY, candidates, seenCandidates);

            const double eps = 1e-5;
            var ifpEdgePts = new List<PointD>(16);

            // 2. NFP vertices inside IFP + NFP edge intersections with IFP boundaries
            for (int i = 0; i < active.Count; i++)
            {
                if (token.IsCancellationRequested) return false;
                var ap = active[i];
                var verts = ap.Piece.Vertices;
                int vn = verts.Length;
                for (int k = 0; k < vn; k++)
                {
                    double vx = verts[k].X + ap.OffX;
                    double vy = verts[k].Y + ap.OffY;
                    if (vx >= ifpMinX - eps && vx <= ifpMaxX + eps &&
                        vy >= ifpMinY - eps && vy <= ifpMaxY + eps)
                    {
                        AddCandidate(
                            Math.Clamp(vx, ifpMinX, ifpMaxX),
                            Math.Clamp(vy, ifpMinY, ifpMaxY),
                            candidates, seenCandidates);
                    }

                    var nextV = verts[(k + 1) % vn];
                    double nx = nextV.X + ap.OffX;
                    double ny = nextV.Y + ap.OffY;
                    ifpEdgePts.Clear();
                    AddSegmentIfpIntersections(vx, vy, nx, ny, ifpMinX, ifpMaxX, ifpMinY, ifpMaxY, ifpEdgePts);
                    for (int m = 0; m < ifpEdgePts.Count; m++)
                    {
                        AddCandidate(ifpEdgePts[m].X, ifpEdgePts[m].Y, candidates, seenCandidates);
                    }
                }
            }

            // 3. Pairwise intersections of active NFP pieces (sorted by MinX for sweep efficiency, capped for speed)
            int count = active.Count;
            int pairwiseCount = 0;
            int maxPairwiseCandidates = placed.Count > 12 ? 600 : 1500;

            for (int i = 0; i < count && pairwiseCount < maxPairwiseCandidates; i++)
            {
                if (token.IsCancellationRequested) return false;
                var a = active[i];
                var va = a.Piece.Vertices;
                int na = va.Length;

                for (int j = i + 1; j < count && pairwiseCount < maxPairwiseCandidates; j++)
                {
                    var b = active[j];
                    if (b.MinX > a.MaxX + eps) break;
                    if (b.MinY > a.MaxY + eps || b.MaxY < a.MinY - eps) continue;

                    var vb = b.Piece.Vertices;
                    int nb = vb.Length;

                    for (int ea = 0; ea < na && pairwiseCount < maxPairwiseCandidates; ea++)
                    {
                        double ax1 = va[ea].X + a.OffX;
                        double ay1 = va[ea].Y + a.OffY;
                        double ax2 = va[(ea + 1) % na].X + a.OffX;
                        double ay2 = va[(ea + 1) % na].Y + a.OffY;

                        double eaMinX = Math.Min(ax1, ax2), eaMaxX = Math.Max(ax1, ax2);
                        double eaMinY = Math.Min(ay1, ay2), eaMaxY = Math.Max(ay1, ay2);
                        if (eaMaxX < b.MinX - eps || eaMinX > b.MaxX + eps ||
                            eaMaxY < b.MinY - eps || eaMinY > b.MaxY + eps)
                            continue;

                        for (int eb = 0; eb < nb; eb++)
                        {
                            double bx1 = vb[eb].X + b.OffX;
                            double by1 = vb[eb].Y + b.OffY;
                            double bx2 = vb[(eb + 1) % nb].X + b.OffX;
                            double by2 = vb[(eb + 1) % nb].Y + b.OffY;

                            if (TrySegmentIntersection(ax1, ay1, ax2, ay2, bx1, by1, bx2, by2, out double ix, out double iy))
                            {
                                if (ix >= ifpMinX - eps && ix <= ifpMaxX + eps &&
                                    iy >= ifpMinY - eps && iy <= ifpMaxY + eps)
                                {
                                    AddCandidate(
                                        Math.Clamp(ix, ifpMinX, ifpMaxX),
                                        Math.Clamp(iy, ifpMinY, ifpMaxY),
                                        candidates, seenCandidates);
                                    pairwiseCount++;
                                    if (pairwiseCount >= maxPairwiseCandidates) break;
                                }
                            }
                        }
                    }
                }
            }

            if (token.IsCancellationRequested) return false;

            // 4. Score-first sorting with early cutoff & break-on-first-feasible
            var scored = new List<(double Primary, double Secondary, double X, double Y)>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                double cx = candidates[i].X;
                double cy = candidates[i].Y;
                double primary = ScorePosition(cx, cy, moving, mode, curMaxX, curMaxY);
                if (primary > scoreCutoff + 1e-6) continue;
                scored.Add((primary, cy * 1e4 + cx, cx, cy));
            }

            if (scored.Count == 0) return false;

            scored.Sort((a, b) =>
            {
                int cmp = a.Primary.CompareTo(b.Primary);
                return cmp != 0 ? cmp : a.Secondary.CompareTo(b.Secondary);
            });

            bool found = false;
            double bestCandX = 0, bestCandY = 0;

            for (int i = 0; i < scored.Count; i++)
            {
                var item = scored[i];
                if (IsInsideAnyActivePiece(item.X, item.Y, active)) continue;

                found = true;
                bestScore = item.Primary;
                bestCandX = item.X;
                bestCandY = item.Y;
                break; // First feasible candidate in sorted score order is optimal
            }

            if (!found) return false;

            // 5. Refine winning placement with exact ray-slide compaction (-X then -Y)
            SlideCompactSingle(ref bestCandX, ref bestCandY, ifpMinX, ifpMinY, active);
            bestX = bestCandX;
            bestY = bestCandY;
            bestScore = ScorePosition(bestX, bestY, moving, mode, curMaxX, curMaxY);
            return true;
        }

        public static void CompactLayout(
            List<PlacedPart> placed,
            double sheetW,
            double sheetH,
            double margin,
            double spacing,
            NfpCache cache)
        {
            if (placed.Count <= 1) return;

            for (int pass = 0; pass < 4; pass++)
            {
                double totalMoved = 0.0;

                // Slide parts closest to origin first
                var order = new List<int>(placed.Count);
                for (int i = 0; i < placed.Count; i++) order.Add(i);
                order.Sort((ia, ib) =>
                {
                    var a = placed[ia];
                    var b = placed[ib];
                    double sa = (a.X + a.Variant.MinX) + (a.Y + a.Variant.MinY);
                    double sb = (b.X + b.Variant.MinX) + (b.Y + b.Variant.MinY);
                    return sa.CompareTo(sb);
                });

                foreach (int idx in order)
                {
                    var cur = placed[idx];
                    double ifpMinX = margin - cur.Variant.MinX;
                    double ifpMinY = margin - cur.Variant.MinY;
                    double origX = cur.X;
                    double origY = cur.Y;

                    if (origX <= ifpMinX + 1e-5 && origY <= ifpMinY + 1e-5) continue;

                    // Collect NFPs from all OTHER placed parts that lie to the bottom/left of current position
                    var active = new List<ActiveNfpPiece>(placed.Count * 2);
                    for (int j = 0; j < placed.Count; j++)
                    {
                        if (j == idx) continue;
                        var other = placed[j];
                        var nfp = cache.GetOrCompute(other.Variant, cur.Variant, spacing);
                        double ox = other.X;
                        double oy = other.Y;

                        if (nfp.MinX + ox > origX + 1e-5 || nfp.MinY + oy > origY + 1e-5)
                            continue;

                        foreach (var piece in nfp.Pieces)
                        {
                            double pMinX = piece.MinX + ox;
                            double pMinY = piece.MinY + oy;
                            if (pMinX > origX + 1e-5 || pMinY > origY + 1e-5) continue;
                            active.Add(new ActiveNfpPiece
                            {
                                Piece = piece,
                                OffX = ox,
                                OffY = oy,
                                MinX = pMinX,
                                MinY = pMinY,
                                MaxX = piece.MaxX + ox,
                                MaxY = piece.MaxY + oy
                            });
                        }
                    }

                    active.Sort((a, b) => a.MinX.CompareTo(b.MinX));

                    double x = origX;
                    double y = origY;
                    SlideCompactSingle(ref x, ref y, ifpMinX, ifpMinY, active);

                    double moved = Math.Abs(origX - x) + Math.Abs(origY - y);
                    if (moved > 1e-6)
                    {
                        cur.X = x;
                        cur.Y = y;
                        placed[idx] = cur;
                        totalMoved += moved;
                    }
                }

                if (totalMoved < 1e-3) break;
            }
        }

        private static List<ActiveNfpPiece> CollectActivePieces(
            PartVariant moving,
            IReadOnlyList<PlacedPart> placed,
            double ifpMinX,
            double ifpMaxX,
            double ifpMinY,
            double ifpMaxY,
            double spacing,
            NfpCache cache)
        {
            const double eps = 1e-5;
            var active = new List<ActiveNfpPiece>(placed.Count * 2);

            for (int pIdx = 0; pIdx < placed.Count; pIdx++)
            {
                var p = placed[pIdx];
                var nfp = cache.GetOrCompute(p.Variant, moving, spacing);
                double ox = p.X;
                double oy = p.Y;

                if (nfp.MaxX + ox < ifpMinX - eps || nfp.MinX + ox > ifpMaxX + eps ||
                    nfp.MaxY + oy < ifpMinY - eps || nfp.MinY + oy > ifpMaxY + eps)
                {
                    continue;
                }

                var pieces = nfp.Pieces;
                for (int k = 0; k < pieces.Length; k++)
                {
                    var piece = pieces[k];
                    double minX = piece.MinX + ox;
                    double maxX = piece.MaxX + ox;
                    double minY = piece.MinY + oy;
                    double maxY = piece.MaxY + oy;

                    if (maxX < ifpMinX - eps || minX > ifpMaxX + eps ||
                        maxY < ifpMinY - eps || minY > ifpMaxY + eps)
                        continue;

                    active.Add(new ActiveNfpPiece
                    {
                        Piece = piece,
                        OffX = ox,
                        OffY = oy,
                        MinX = minX,
                        MinY = minY,
                        MaxX = maxX,
                        MaxY = maxY
                    });
                }
            }

            active.Sort((a, b) => a.MinX.CompareTo(b.MinX));
            return active;
        }

        private static bool IsInsideAnyActivePiece(double x, double y, List<ActiveNfpPiece> active)
        {
            const double eps = 1e-5;
            for (int i = 0; i < active.Count; i++)
            {
                var ap = active[i];
                if (ap.MinX >= x - eps) break;
                if (x >= ap.MaxX - eps || y <= ap.MinY + eps || y >= ap.MaxY - eps) continue;
                if (ap.Piece.ContainsStrictly(x - ap.OffX, y - ap.OffY, eps))
                    return true;
            }
            return false;
        }

        private static void SlideCompactSingle(
            ref double x,
            ref double y,
            double ifpMinX,
            double ifpMinY,
            List<ActiveNfpPiece> active)
        {
            for (int iter = 0; iter < 4; iter++)
            {
                double startX = x;
                double startY = y;

                // Slide left (-X)
                double maxSlideX = x - ifpMinX;
                if (maxSlideX > 1e-6)
                {
                    double allowed = maxSlideX;
                    for (int i = 0; i < active.Count; i++)
                    {
                        var ap = active[i];
                        if (ap.MinX > x + 1e-5) break;
                        if (y <= ap.MinY + 1e-6 || y >= ap.MaxY - 1e-6 || ap.MaxX < x - allowed - 1e-5)
                            continue;
                        double d = ap.Piece.RaySlideLeftDistance(x - ap.OffX, y - ap.OffY, 1e-6);
                        if (d < allowed) allowed = d;
                        if (allowed <= 1e-7) { allowed = 0; break; }
                    }
                    if (allowed > 1e-7) x -= allowed;
                }

                // Slide down (-Y)
                double maxSlideY = y - ifpMinY;
                if (maxSlideY > 1e-6)
                {
                    double allowed = maxSlideY;
                    for (int i = 0; i < active.Count; i++)
                    {
                        var ap = active[i];
                        if (ap.MinX >= x - 1e-6) break;
                        if (x >= ap.MaxX - 1e-6 || ap.MinY > y + 1e-5 || ap.MaxY < y - allowed - 1e-5)
                            continue;
                        double d = ap.Piece.RaySlideDownDistance(x - ap.OffX, y - ap.OffY, 1e-6);
                        if (d < allowed) allowed = d;
                        if (allowed <= 1e-7) { allowed = 0; break; }
                    }
                    if (allowed > 1e-7) y -= allowed;
                }

                if (Math.Abs(startX - x) + Math.Abs(startY - y) < 1e-5)
                    break;
            }
        }

        private static double ScorePosition(
            double x,
            double y,
            PartVariant moving,
            GravityMode mode,
            double curMaxX,
            double curMaxY)
        {
            double newMaxX = Math.Max(curMaxX, x + moving.MaxX);
            double newMaxY = Math.Max(curMaxY, y + moving.MaxY);

            return mode switch
            {
                GravityMode.BoundingBoxArea => newMaxX * newMaxY + 1e-3 * (newMaxX + newMaxY) + 1e-6 * (y * 100.0 + x),
                GravityMode.StripLeft => newMaxX * 1e4 + newMaxY + 1e-3 * x + 1e-5 * y,
                GravityMode.StripBottom => newMaxY * 1e4 + newMaxX + 1e-3 * y + 1e-5 * x,
                GravityMode.CornerHug => (x + moving.MinX) + (y + moving.MinY) + 1e-3 * (newMaxX * newMaxY),
                _ => newMaxX * newMaxY
            };
        }

        private static void AddSegmentIfpIntersections(
            double x1, double y1, double x2, double y2,
            double minX, double maxX, double minY, double maxY,
            List<PointD> candidates)
        {
            double dx = x2 - x1;
            double dy = y2 - y1;
            const double eps = 1e-6;

            if (Math.Abs(dx) > 1e-11)
            {
                double tMin = (minX - x1) / dx;
                if (tMin >= -eps && tMin <= 1.0 + eps)
                {
                    double iy = y1 + Math.Clamp(tMin, 0.0, 1.0) * dy;
                    if (iy >= minY - eps && iy <= maxY + eps)
                        candidates.Add(new PointD(minX, Math.Clamp(iy, minY, maxY)));
                }

                double tMax = (maxX - x1) / dx;
                if (tMax >= -eps && tMax <= 1.0 + eps)
                {
                    double iy = y1 + Math.Clamp(tMax, 0.0, 1.0) * dy;
                    if (iy >= minY - eps && iy <= maxY + eps)
                        candidates.Add(new PointD(maxX, Math.Clamp(iy, minY, maxY)));
                }
            }

            if (Math.Abs(dy) > 1e-11)
            {
                double tMin = (minY - y1) / dy;
                if (tMin >= -eps && tMin <= 1.0 + eps)
                {
                    double ix = x1 + Math.Clamp(tMin, 0.0, 1.0) * dx;
                    if (ix >= minX - eps && ix <= maxX + eps)
                        candidates.Add(new PointD(Math.Clamp(ix, minX, maxX), minY));
                }

                double tMax = (maxY - y1) / dy;
                if (tMax >= -eps && tMax <= 1.0 + eps)
                {
                    double ix = x1 + Math.Clamp(tMax, 0.0, 1.0) * dx;
                    if (ix >= minX - eps && ix <= maxX + eps)
                        candidates.Add(new PointD(Math.Clamp(ix, minX, maxX), maxY));
                }
            }
        }

        private static bool TrySegmentIntersection(
            double x1, double y1, double x2, double y2,
            double x3, double y3, double x4, double y4,
            out double ix, out double iy)
        {
            ix = 0;
            iy = 0;
            double dax = x2 - x1;
            double day = y2 - y1;
            double dbx = x4 - x3;
            double dby = y4 - y3;

            double denom = dax * dby - day * dbx;
            if (Math.Abs(denom) <= 1e-11) return false;

            double rx = x3 - x1;
            double ry = y3 - y1;
            double t = (rx * dby - ry * dbx) / denom;
            double u = (rx * day - ry * dax) / denom;

            const double eps = 1e-7;
            if (t >= -eps && t <= 1.0 + eps && u >= -eps && u <= 1.0 + eps)
            {
                t = Math.Clamp(t, 0.0, 1.0);
                ix = x1 + t * dax;
                iy = y1 + t * day;
                return true;
            }
            return false;
        }
    }
}
