/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using grbl_burn_em.Data.Geometry;

namespace grbl_burn_em.Data.Generators
{
    public class NestingManager
    {
        private static NestingManager? _instance;
        public static NestingManager Instance => _instance ??= new NestingManager();

        public event Action<int, int>? ProgressChanged;
        public event Action<string>? StatusChanged;
        public event Action<string>? LogMessage;
        public event Action<Polygon>? OnPartPlaced;
        public event Action<List<Polygon>, double>? OnLayoutImproved;

        // Legacy grid configuration retained for backwards compatibility
        public double Alpha { get; set; } = 0.15;
        public double Beta { get; set; } = 0.1;
        public double Theta { get; set; } = 45;
        public SizeF SheetSize { get; set; } = new SizeF(800, 600);

        // State-of-the-art NFP + Metaheuristic Configuration
        public double PartSpacing { get; set; } = 0.0;
        public double SheetMargin { get; set; } = 0.0;
        public int OptimizationIterations { get; set; } = 30;
        public double MaxTimeSeconds { get; set; } = 8.0;
        public bool AllowNestingInHoles { get; set; } = false;

        // Output Telemetry
        public double Utilization { get; private set; }
        public PolygonBounds? LastUsedBounds { get; private set; }

        private void Log(string msg) => LogMessage?.Invoke(msg);
        private void ReportStatus(string msg) => StatusChanged?.Invoke(msg);

        public class NestingResult
        {
            public LaserObject OriginalObject { get; set; } = default!;
            public Polygon PlacedPolygon { get; set; } = default!;
            public double Rotation { get; set; }       // Relative CCW rotation (degrees) around Pivot
            public PointD Pivot { get; set; }          // Original world pivot before rotation
            public PointD Translation { get; set; }    // World shift applied after rotation
            public bool IsPlaced { get; set; } = true;
        }

        private sealed class PartSpec
        {
            public int Index { get; init; }
            public int ShapeId { get; init; }
            public LaserObject Original { get; init; } = default!;
            public Polygon SourcePolygon { get; init; } = default!;
            public PointD OriginalPivot { get; init; }
            public double MaterialArea { get; init; }
            public double Perimeter { get; init; }
            public List<PartVariant> Variants { get; init; } = new List<PartVariant>();
        }

        private sealed class LayoutEvaluation
        {
            public int PlacedCount { get; set; }
            public double UsedMaxX { get; set; }
            public double UsedMaxY { get; set; }
            public double UsedArea { get; set; }
            public double UsedPerimeter { get; set; }
            public GravityMode Mode { get; set; }
            public int[] Order { get; set; } = Array.Empty<int>();
            public List<PlacedPart> Placed { get; set; } = new List<PlacedPart>();
            public List<int> UnplacedIndices { get; set; } = new List<int>();

            public bool IsBetterThan(LayoutEvaluation other)
            {
                if (PlacedCount != other.PlacedCount)
                    return PlacedCount > other.PlacedCount;

                if (UsedArea < other.UsedArea - 1e-4) return true;
                if (UsedArea > other.UsedArea + 1e-4) return false;

                return UsedPerimeter < other.UsedPerimeter - 1e-4;
            }
        }

        public async Task<List<NestingResult>> RunNesting(List<LaserObject> objects, CancellationToken token)
        {
            Utilization = 0;
            LastUsedBounds = null;

            return await Task.Run(() => RunNestingCore(objects, token));
        }

        private List<NestingResult> RunNestingCore(List<LaserObject> objects, CancellationToken token)
        {
            var results = new List<NestingResult>();
            if (objects == null || objects.Count == 0) return results;

            var sw = Stopwatch.StartNew();

            double sheetW = SheetSize.Width;
            double sheetH = SheetSize.Height;
            double margin = Math.Max(0.0, SheetMargin);
            double spacing = Math.Max(0.0, PartSpacing);
            double totalBudgetSec = Math.Max(0.5, MaxTimeSeconds);

            // 1. Convert objects & build PartSpecs with deduplicated ShapeIds and convex decompositions
            ProgressChanged?.Invoke(0, 100);
            ReportStatus($"Preparing {objects.Count} objects...");
            var parts = BuildPartSpecs(objects, spacing, token);
            if (parts.Count == 0 || token.IsCancellationRequested) return results;

            var nfpCache = new NfpCache();

            // 2. Stage 1 & 2: Deterministic Multi-Heuristic Parallel Baseline
            int totalParts = parts.Count;
            ProgressChanged?.Invoke(10, 100);

            var initialSeeds = BuildDeterministicSeeds(parts);
            var evaluatedSeeds = new LayoutEvaluation[initialSeeds.Count];

            // Always complete seed #0 in full with live part-by-part rendering
            ReportStatus($"Initial pass: placing {totalParts} parts...");
            int liveCount = 0;
            evaluatedSeeds[0] = EvaluateSequence(
                initialSeeds[0].Order, initialSeeds[0].Mode, parts,
                sheetW, sheetH, margin, spacing, nfpCache, sw, double.MaxValue, token,
                allowParallelRotations: true,
                onPartPlacedLive: (placedPart, _, _) =>
                {
                    int cur = Interlocked.Increment(ref liveCount);
                    var poly = placedPart.Variant.LocalPolygon.Translate(placedPart.X, placedPart.Y);
                    OnPartPlaced?.Invoke(poly);
                    int pct = 10 + (int)(30.0 * cur / Math.Max(1, totalParts));
                    ProgressChanged?.Invoke(Math.Min(40, pct), 100);
                    ReportStatus($"Initial pass: placed {cur}/{totalParts} ({sw.Elapsed.TotalSeconds:F1}s)...");
                });

            LayoutEvaluation? best = evaluatedSeeds[0];
            if (best == null) return results;

            NfpEngine.CompactLayout(best.Placed, sheetW, sheetH, margin, spacing, nfpCache);
            RecomputeMetrics(best, margin);
            UpdateUtilizationAndBounds(best, parts, margin);
            NotifyBestLayout(best, parts, emitPerPart: false);
            ProgressChanged?.Invoke(40, 100);

            if (initialSeeds.Count > 1 && !token.IsCancellationRequested && sw.Elapsed.TotalSeconds < totalBudgetSec * 0.70)
            {
                double seedDeadline = totalBudgetSec * 0.75;
                int extraSeeds = initialSeeds.Count - 1;
                int completedSeeds = 0;
                var bestLock = new object();

                try
                {
                    Parallel.For(1, initialSeeds.Count, new ParallelOptions
                    {
                        CancellationToken = token
                    }, idx =>
                    {
                        if (sw.Elapsed.TotalSeconds >= seedDeadline) return;
                        var (order, mode) = initialSeeds[idx];
                        var ev = EvaluateSequence(order, mode, parts, sheetW, sheetH, margin, spacing, nfpCache, sw, seedDeadline, token);
                        evaluatedSeeds[idx] = ev;

                        int done = Interlocked.Increment(ref completedSeeds);
                        lock (bestLock)
                        {
                            if (ev.PlacedCount >= best.PlacedCount &&
                                (ev.IsBetterThan(best) || ev.UsedArea <= best.UsedArea * 1.03))
                            {
                                NfpEngine.CompactLayout(ev.Placed, sheetW, sheetH, margin, spacing, nfpCache);
                                RecomputeMetrics(ev, margin);
                            }

                            if (ev.IsBetterThan(best))
                            {
                                best = ev;
                                UpdateUtilizationAndBounds(best, parts, margin);
                                NotifyBestLayout(best, parts, emitPerPart: false);
                            }

                            double uw = LastUsedBounds?.Width ?? 0;
                            double uh = LastUsedBounds?.Height ?? 0;
                            ProgressChanged?.Invoke(40 + (int)(20.0 * done / extraSeeds), 100);
                            ReportStatus($"Heuristic {done}/{extraSeeds} ({sw.Elapsed.TotalSeconds:F1}s) | Best: {uw:F0}x{uh:F0} mm ({Utilization:F1}%)");
                        }
                    });
                }
                catch (OperationCanceledException) { }
            }

            ProgressChanged?.Invoke(60, 100);

            // 3. Stage 3: Genetic Algorithm + Local Search over permutation & gravity mode
            if (totalParts > 2 && OptimizationIterations > 0 && !token.IsCancellationRequested)
            {
                best = RunGeneticOptimization(
                    best,
                    evaluatedSeeds,
                    parts,
                    sheetW,
                    sheetH,
                    margin,
                    spacing,
                    nfpCache,
                    sw,
                    token);
            }

            NfpEngine.CompactLayout(best.Placed, sheetW, sheetH, margin, spacing, nfpCache);
            RecomputeMetrics(best, margin);
            UpdateUtilizationAndBounds(best, parts, margin);
            NotifyBestLayout(best, parts, emitPerPart: false);
            ProgressChanged?.Invoke(100, 100);

            // 4. Convert PlacedParts to NestingResults
            foreach (var placed in best.Placed)
            {
                var spec = parts[placed.PartIndex];
                var worldPoly = placed.Variant.LocalPolygon.Translate(placed.X, placed.Y);
                var translation = new PointD(placed.X - spec.OriginalPivot.X, placed.Y - spec.OriginalPivot.Y);

                results.Add(new NestingResult
                {
                    OriginalObject = spec.Original,
                    PlacedPolygon = worldPoly,
                    Rotation = placed.Variant.AngleDeg,
                    Pivot = spec.OriginalPivot,
                    Translation = translation,
                    IsPlaced = true
                });
            }

            // 5. Arrange any genuinely unplaced objects neatly outside the right side of the sheet
            if (best.UnplacedIndices.Count > 0)
            {
                double cursorX = sheetW + Math.Max(10.0, spacing + 5.0);
                double cursorY = margin;
                double rowHeight = 0;

                foreach (int pIdx in best.UnplacedIndices)
                {
                    if (token.IsCancellationRequested) break;
                    var spec = parts[pIdx];
                    var poly = spec.SourcePolygon;

                    double dx = cursorX - poly.Bounds.MinX;
                    double dy = cursorY - poly.Bounds.MinY;
                    var placedPoly = poly.Translate(dx, dy);

                    if (placedPoly.Bounds.Height > rowHeight) rowHeight = placedPoly.Bounds.Height;

                    results.Add(new NestingResult
                    {
                        OriginalObject = spec.Original,
                        PlacedPolygon = placedPoly,
                        Rotation = 0,
                        Pivot = spec.OriginalPivot,
                        Translation = new PointD(dx, dy),
                        IsPlaced = false
                    });

                    OnPartPlaced?.Invoke(placedPoly);

                    cursorX += placedPoly.Bounds.Width + Math.Max(5.0, spacing);
                    if (cursorX > sheetW * 2.5)
                    {
                        cursorX = sheetW + Math.Max(10.0, spacing + 5.0);
                        cursorY += rowHeight + Math.Max(5.0, spacing);
                        rowHeight = 0;
                    }
                }
            }

            Log($"NFP Nesting complete in {sw.Elapsed.TotalMilliseconds:F0} ms: placed {best.PlacedCount}/{totalParts}, utilization {Utilization:F1}%.");
            return results;
        }

        private List<PartSpec> BuildPartSpecs(List<LaserObject> objects, double spacing, CancellationToken token)
        {
            var rawSpecs = new List<(LaserObject Obj, Polygon Poly, PointD Pivot, Polygon Centered, double Area, double Perim)>();
            var shapeHashes = new Dictionary<string, int>();
            var shapeVariantsCache = new Dictionary<int, List<PartVariant>>();

            var rotations = BuildCandidateRotations();
            int maxVerts = objects.Count >= 15 ? 20 : 32;
            int maxPieces = objects.Count >= 15 ? 5 : 10;

            foreach (var obj in objects)
            {
                if (token.IsCancellationRequested) break;
                var poly = ConvertToPolygon(obj);
                if (poly == null || (poly.Points.Count < 3 && poly.Children.Count == 0))
                {
                    Log($"Skipping object {obj.Name} (Unsupported type or empty)");
                    continue;
                }

                var b = poly.Bounds;
                var pivot = new PointD(0.5 * (b.MinX + b.MaxX), 0.5 * (b.MinY + b.MaxY));
                var centered = poly.Translate(-pivot.X, -pivot.Y);

                double area = ComputeMaterialArea(centered);
                double perim = ComputePerimeter(centered);
                rawSpecs.Add((obj, poly, pivot, centered, area, perim));
            }

            var specs = new List<PartSpec>(rawSpecs.Count);
            for (int i = 0; i < rawSpecs.Count; i++)
            {
                if (token.IsCancellationRequested) break;
                var raw = rawSpecs[i];
                string shapeKey = ComputeShapeSignature(raw.Centered);
                if (!shapeHashes.TryGetValue(shapeKey, out int shapeId))
                {
                    shapeId = shapeHashes.Count + 1;
                    shapeHashes[shapeKey] = shapeId;
                    shapeVariantsCache[shapeId] = BuildVariantsForShape(shapeId, raw.Centered, raw.Area, rotations, spacing, maxVerts, maxPieces);
                }

                specs.Add(new PartSpec
                {
                    Index = i,
                    ShapeId = shapeId,
                    Original = raw.Obj,
                    SourcePolygon = raw.Poly,
                    OriginalPivot = raw.Pivot,
                    MaterialArea = raw.Area,
                    Perimeter = raw.Perim,
                    Variants = shapeVariantsCache[shapeId]
                });

                int pct = 1 + (int)(9.0 * (i + 1) / Math.Max(1, rawSpecs.Count));
                ProgressChanged?.Invoke(pct, 100);
                ReportStatus($"Preparing shape {i + 1}/{rawSpecs.Count}...");
            }

            return specs;
        }

        private List<double> BuildCandidateRotations()
        {
            var rotations = new List<double>();
            double stepTheta = Theta > 0 ? Theta : 90.0;
            for (double angle = 0; angle < 360.0 - 1e-6; angle += stepTheta)
            {
                rotations.Add(angle);
            }
            if (rotations.Count == 0) rotations.Add(0.0);
            return rotations;
        }

        private static List<PartVariant> BuildVariantsForShape(
            int shapeId,
            Polygon centeredPoly,
            double materialArea,
            List<double> rotations,
            double spacing,
            int maxVertices,
            int maxPieces)
        {
            // Decompose ONCE at 0 deg per unique shape, then rotate and pre-dilate pieces once per variant
            var basePieces = DecomposePolygonTree(centeredPoly, maxVertices, maxPieces, out double safetyInflation);
            double solidInfl = safetyInflation + spacing;
            double negInfl = safetyInflation;
            List<PointD>? solidDisk = solidInfl > 1e-6 ? PolygonDecomposer.CreateSpacingDisk(solidInfl, 8) : null;
            List<PointD>? negDisk = negInfl > 1e-6 ? PolygonDecomposer.CreateSpacingDisk(negInfl, 8) : null;

            var variants = new List<PartVariant>(rotations.Count);
            var seenSignatures = new HashSet<string>();

            for (int rIdx = 0; rIdx < rotations.Count; rIdx++)
            {
                double angle = rotations[rIdx];
                var rotated = Math.Abs(angle) < 1e-9 ? centeredPoly : centeredPoly.Rotate(angle, new PointD(0, 0));

                string rotSig = ComputeNormalizedRotationSignature(rotated);
                if (!seenSignatures.Add(rotSig))
                    continue;

                var solidPieces = new List<ConvexPiece>(basePieces.Count);
                var negatedPieces = new List<ConvexPiece>(basePieces.Count);

                foreach (var bp in basePieces)
                {
                    var rotPiece = PolygonDecomposer.EnsureCCW(PolygonDecomposer.RotatePolygon(bp, angle));
                    if (rotPiece.Count < 3) continue;

                    var negPiece = PolygonDecomposer.NegatePolygon(rotPiece);
                    var finalSolid = solidDisk != null ? PolygonDecomposer.ComputeConvexMinkowskiSum(rotPiece, solidDisk) : rotPiece;
                    var finalNeg = negDisk != null ? PolygonDecomposer.ComputeConvexMinkowskiSum(negPiece, negDisk) : negPiece;

                    if (finalSolid.Count >= 3) solidPieces.Add(new ConvexPiece(finalSolid));
                    if (finalNeg.Count >= 3) negatedPieces.Add(new ConvexPiece(finalNeg));
                }

                if (solidPieces.Count == 0 || negatedPieces.Count == 0) continue;

                variants.Add(new PartVariant
                {
                    ShapeId = shapeId,
                    RotationIndex = variants.Count,
                    AngleDeg = angle,
                    LocalPolygon = rotated,
                    SolidPieces = solidPieces,
                    NegatedPieces = negatedPieces,
                    MinX = rotated.Bounds.MinX,
                    MinY = rotated.Bounds.MinY,
                    MaxX = rotated.Bounds.MaxX,
                    MaxY = rotated.Bounds.MaxY,
                    Area = materialArea,
                    SafetyInflation = safetyInflation
                });
            }

            return variants;
        }

        private static List<List<PointD>> DecomposePolygonTree(
            Polygon poly,
            int maxVertices,
            int maxPieces,
            out double safetyInflation)
        {
            var allPieces = new List<List<PointD>>();
            safetyInflation = 0.0;

            if (poly.Points.Count >= 3)
            {
                if (poly.Holes.Count > 0)
                {
                    var holeLists = new List<List<PointD>>(poly.Holes.Count);
                    foreach (var h in poly.Holes)
                    {
                        if (h.Points.Count >= 3) holeLists.Add(h.Points);
                    }
                    allPieces.AddRange(PolygonDecomposer.DecomposeToConvex(poly.Points, holeLists));
                }
                else
                {
                    var simplified = PolygonDecomposer.SimplifyConservativeForNesting(poly.Points, maxVertices, out double inf);
                    if (inf > safetyInflation) safetyInflation = inf;
                    var rawPieces = PolygonDecomposer.DecomposeToConvex(simplified, null);
                    allPieces.AddRange(PolygonDecomposer.ReduceConvexPiecesConservative(rawPieces, maxPieces));
                }
            }

            foreach (var child in poly.Children)
            {
                var childPieces = DecomposePolygonTree(child, maxVertices, maxPieces, out double childInf);
                if (childInf > safetyInflation) safetyInflation = childInf;
                allPieces.AddRange(childPieces);
            }

            return allPieces;
        }

        private List<(int[] Order, GravityMode Mode)> BuildDeterministicSeeds(List<PartSpec> parts)
        {
            int n = parts.Count;
            var orderByArea = Enumerable.Range(0, n)
                .OrderByDescending(i => parts[i].MaterialArea)
                .ThenByDescending(i => Math.Max(parts[i].SourcePolygon.Bounds.Width, parts[i].SourcePolygon.Bounds.Height))
                .ToArray();

            var orderByMaxDim = Enumerable.Range(0, n)
                .OrderByDescending(i => Math.Max(parts[i].SourcePolygon.Bounds.Width, parts[i].SourcePolygon.Bounds.Height))
                .ThenByDescending(i => parts[i].MaterialArea)
                .ToArray();

            var orderByPerimeter = Enumerable.Range(0, n)
                .OrderByDescending(i => parts[i].Perimeter)
                .ThenByDescending(i => parts[i].MaterialArea)
                .ToArray();

            var orderByBoundsArea = Enumerable.Range(0, n)
                .OrderByDescending(i => parts[i].SourcePolygon.Bounds.Width * parts[i].SourcePolygon.Bounds.Height)
                .ToArray();

            var orderByWidth = Enumerable.Range(0, n)
                .OrderByDescending(i => parts[i].SourcePolygon.Bounds.Width)
                .ThenByDescending(i => parts[i].SourcePolygon.Bounds.Height)
                .ToArray();

            var orderByHeight = Enumerable.Range(0, n)
                .OrderByDescending(i => parts[i].SourcePolygon.Bounds.Height)
                .ThenByDescending(i => parts[i].SourcePolygon.Bounds.Width)
                .ToArray();

            return new List<(int[], GravityMode)>
            {
                (orderByArea, GravityMode.BoundingBoxArea),
                (orderByArea, GravityMode.StripLeft),
                (orderByArea, GravityMode.StripBottom),
                (orderByArea, GravityMode.CornerHug),
                (orderByMaxDim, GravityMode.BoundingBoxArea),
                (orderByPerimeter, GravityMode.BoundingBoxArea),
                (orderByBoundsArea, GravityMode.CornerHug),
                (orderByWidth, GravityMode.StripBottom),
                (orderByHeight, GravityMode.StripLeft)
            };
        }

        private LayoutEvaluation RunGeneticOptimization(
            LayoutEvaluation initialBest,
            LayoutEvaluation[] initialSeeds,
            List<PartSpec> parts,
            double sheetW,
            double sheetH,
            double margin,
            double spacing,
            NfpCache nfpCache,
            Stopwatch sw,
            CancellationToken token)
        {
            var best = initialBest;
            int popSize = Math.Min(18, Math.Max(10, parts.Count + 4));
            var population = new List<LayoutEvaluation>(popSize);

            foreach (var seed in initialSeeds.Where(s => s != null))
            {
                if (population.Count < popSize) population.Add(seed);
            }

            var rng = new Random(42);
            var modes = new[] { GravityMode.BoundingBoxArea, GravityMode.StripLeft, GravityMode.StripBottom, GravityMode.CornerHug };

            double deadlineSec = Math.Max(0.2, MaxTimeSeconds);
            while (population.Count < popSize && !token.IsCancellationRequested && sw.Elapsed.TotalSeconds < deadlineSec)
            {
                var parent = population[rng.Next(population.Count)];
                var childOrder = MutateOrder(parent.Order, rng);
                var childMode = rng.NextDouble() < 0.25 ? modes[rng.Next(modes.Length)] : parent.Mode;
                var eval = EvaluateSequence(childOrder, childMode, parts, sheetW, sheetH, margin, spacing, nfpCache, sw, deadlineSec, token);
                if (eval.PlacedCount == 0 && parts.Count > 0 && sw.Elapsed.TotalSeconds >= deadlineSec) break;
                population.Add(eval);
                if (eval.IsBetterThan(best))
                {
                    NfpEngine.CompactLayout(eval.Placed, sheetW, sheetH, margin, spacing, nfpCache);
                    RecomputeMetrics(eval, margin);
                    best = eval;
                    UpdateUtilizationAndBounds(best, parts, margin);
                    NotifyBestLayout(best, parts, emitPerPart: false);
                }
                ReportStatus($"Seeding optimizer {population.Count}/{popSize} ({sw.Elapsed.TotalSeconds:F1}s) | Best: {Utilization:F1}%");
            }

            int maxGens = Math.Max(1, OptimizationIterations);
            int stagnantGens = 0;

            for (int gen = 0; gen < maxGens; gen++)
            {
                if (token.IsCancellationRequested || sw.Elapsed.TotalSeconds >= deadlineSec)
                    break;

                population.Sort((a, b) => a.IsBetterThan(b) ? -1 : (b.IsBetterThan(a) ? 1 : 0));

                int eliteCount = Math.Max(2, popSize / 4);
                var nextPop = new List<LayoutEvaluation>(popSize);
                for (int i = 0; i < eliteCount; i++) nextPop.Add(population[i]);

                var offsprings = new List<(int[] Order, GravityMode Mode)>(popSize - eliteCount);
                while (offsprings.Count < popSize - eliteCount)
                {
                    var p1 = TournamentSelect(population, rng);
                    var p2 = TournamentSelect(population, rng);

                    int[] childOrder = rng.NextDouble() < 0.7
                        ? OrderCrossover(p1.Order, p2.Order, rng)
                        : (int[])p1.Order.Clone();

                    childOrder = MutateOrder(childOrder, rng);
                    var childMode = rng.NextDouble() < 0.8 ? p1.Mode : modes[rng.Next(modes.Length)];
                    offsprings.Add((childOrder, childMode));
                }

                var evaluatedOffspring = new LayoutEvaluation[offsprings.Count];
                try
                {
                    Parallel.For(0, offsprings.Count, new ParallelOptions { CancellationToken = token }, i =>
                    {
                        if (sw.Elapsed.TotalSeconds >= deadlineSec) return;
                        var (ord, m) = offsprings[i];
                        var ev = EvaluateSequence(ord, m, parts, sheetW, sheetH, margin, spacing, nfpCache, sw, deadlineSec, token);
                        if (sw.Elapsed.TotalSeconds < deadlineSec || ev.PlacedCount == parts.Count)
                        {
                            evaluatedOffspring[i] = ev;
                        }
                    });
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                bool improved = false;
                foreach (var eval in evaluatedOffspring)
                {
                    if (eval == null) continue;
                    nextPop.Add(eval);

                    // Run full compaction if competitive with best
                    if (eval.PlacedCount >= best.PlacedCount &&
                        (eval.IsBetterThan(best) || eval.UsedArea <= best.UsedArea * 1.04))
                    {
                        NfpEngine.CompactLayout(eval.Placed, sheetW, sheetH, margin, spacing, nfpCache);
                        RecomputeMetrics(eval, margin);
                    }

                    if (eval.IsBetterThan(best))
                    {
                        best = eval;
                        improved = true;
                        UpdateUtilizationAndBounds(best, parts, margin);
                        NotifyBestLayout(best, parts, emitPerPart: false);
                    }
                }

                while (nextPop.Count < popSize && nextPop.Count > 0)
                {
                    nextPop.Add(nextPop[0]);
                }
                population = nextPop;

                if (improved) stagnantGens = 0;
                else stagnantGens++;

                double frac = Math.Clamp(Math.Max((gen + 1.0) / maxGens, sw.Elapsed.TotalSeconds / deadlineSec), 0.0, 1.0);
                int pct = 60 + (int)(38.0 * frac);
                ProgressChanged?.Invoke(Math.Min(98, pct), 100);

                double uw = LastUsedBounds?.Width ?? 0;
                double uh = LastUsedBounds?.Height ?? 0;
                ReportStatus($"Optimizing gen {gen + 1}/{maxGens} ({sw.Elapsed.TotalSeconds:F1}s) | Best: {uw:F1}x{uh:F1} mm ({Utilization:F1}%)");

                if (stagnantGens >= 8 && best.PlacedCount == parts.Count)
                    break;
            }

            return best;
        }

        private static LayoutEvaluation TournamentSelect(List<LayoutEvaluation> pop, Random rng)
        {
            var a = pop[rng.Next(pop.Count)];
            var b = pop[rng.Next(pop.Count)];
            return a.IsBetterThan(b) ? a : b;
        }

        private static int[] OrderCrossover(int[] p1, int[] p2, Random rng)
        {
            int n = p1.Length;
            if (n <= 2) return (int[])p1.Clone();

            int a = rng.Next(n);
            int b = rng.Next(n);
            if (a > b) (a, b) = (b, a);

            var child = new int[n];
            Array.Fill(child, -1);
            var used = new HashSet<int>();

            for (int i = a; i <= b; i++)
            {
                child[i] = p1[i];
                used.Add(p1[i]);
            }

            int writeIdx = (b + 1) % n;
            for (int k = 0; k < n; k++)
            {
                int val = p2[(b + 1 + k) % n];
                if (!used.Contains(val))
                {
                    child[writeIdx] = val;
                    writeIdx = (writeIdx + 1) % n;
                }
            }
            return child;
        }

        private static int[] MutateOrder(int[] order, Random rng)
        {
            var res = (int[])order.Clone();
            int n = res.Length;
            if (n < 2) return res;

            double r = rng.NextDouble();
            if (r < 0.45)
            {
                // Swap two elements
                int i = rng.Next(n);
                int j = rng.Next(n);
                (res[i], res[j]) = (res[j], res[i]);
            }
            else if (r < 0.8)
            {
                // Move one element to another position
                int from = rng.Next(n);
                int to = rng.Next(n);
                if (from != to)
                {
                    int val = res[from];
                    if (from < to)
                    {
                        Array.Copy(res, from + 1, res, from, to - from);
                    }
                    else
                    {
                        Array.Copy(res, to, res, to + 1, from - to);
                    }
                    res[to] = val;
                }
            }
            else
            {
                // Reverse a subsegment
                int a = rng.Next(n);
                int b = rng.Next(n);
                if (a > b) (a, b) = (b, a);
                Array.Reverse(res, a, b - a + 1);
            }

            return res;
        }

        private static LayoutEvaluation EvaluateSequence(
            int[] order,
            GravityMode mode,
            List<PartSpec> parts,
            double sheetW,
            double sheetH,
            double margin,
            double spacing,
            NfpCache cache,
            Stopwatch sw,
            double deadlineSec,
            CancellationToken token,
            bool allowParallelRotations = false,
            Action<PlacedPart, int, int>? onPartPlacedLive = null)
        {
            var placed = new List<PlacedPart>(order.Length);
            var unplaced = new List<int>();
            double curMaxX = margin;
            double curMaxY = margin;

            foreach (int pIdx in order)
            {
                if (token.IsCancellationRequested || sw.Elapsed.TotalSeconds >= deadlineSec)
                {
                    unplaced.Add(pIdx);
                    continue;
                }
                var spec = parts[pIdx];

                PartVariant? bestVariant = null;
                double bestX = 0, bestY = 0;
                double bestScore = double.MaxValue;
                double bestAngleTie = double.MaxValue;

                if (allowParallelRotations && placed.Count >= 4 && spec.Variants.Count >= 4)
                {
                    int vCount = spec.Variants.Count;
                    var candResults = new (bool Ok, double X, double Y, double Score, double AngleTie, PartVariant Variant)[vCount];
                    Parallel.For(0, vCount, vIdx =>
                    {
                        if (token.IsCancellationRequested || sw.Elapsed.TotalSeconds >= deadlineSec) return;
                        var variant = spec.Variants[vIdx];
                        if (NfpEngine.TryFindBestPlacement(
                            variant, placed, sheetW, sheetH, margin, spacing,
                            mode, curMaxX, curMaxY, cache,
                            out double px, out double py, out double score, token))
                        {
                            double angleTie = Math.Abs(variant.AngleDeg % 90.0) < 1e-6 ? 0.0 : 1.0;
                            candResults[vIdx] = (true, px, py, score, angleTie, variant);
                        }
                    });

                    for (int vIdx = 0; vIdx < vCount; vIdx++)
                    {
                        var cr = candResults[vIdx];
                        if (!cr.Ok) continue;
                        if (bestVariant == null ||
                            cr.Score < bestScore - 1e-6 ||
                            (Math.Abs(cr.Score - bestScore) <= 1e-6 && cr.AngleTie < bestAngleTie))
                        {
                            bestVariant = cr.Variant;
                            bestX = cr.X;
                            bestY = cr.Y;
                            bestScore = cr.Score;
                            bestAngleTie = cr.AngleTie;
                        }
                    }
                }
                else
                {
                    foreach (var variant in spec.Variants)
                    {
                        if (token.IsCancellationRequested || sw.Elapsed.TotalSeconds >= deadlineSec) break;
                        double cutoff = bestVariant != null ? bestScore : double.MaxValue;
                        if (NfpEngine.TryFindBestPlacement(
                            variant, placed, sheetW, sheetH, margin, spacing,
                            mode, curMaxX, curMaxY, cache,
                            out double px, out double py, out double score, token, cutoff))
                        {
                            double angleTie = Math.Abs(variant.AngleDeg % 90.0) < 1e-6 ? 0.0 : 1.0;
                            if (bestVariant == null ||
                                score < bestScore - 1e-6 ||
                                (Math.Abs(score - bestScore) <= 1e-6 && angleTie < bestAngleTie))
                            {
                                bestVariant = variant;
                                bestX = px;
                                bestY = py;
                                bestScore = score;
                                bestAngleTie = angleTie;
                            }
                        }
                    }
                }

                if (bestVariant != null)
                {
                    var pp = new PlacedPart
                    {
                        Variant = bestVariant,
                        X = bestX,
                        Y = bestY,
                        PartIndex = pIdx
                    };
                    placed.Add(pp);
                    onPartPlacedLive?.Invoke(pp, placed.Count, order.Length);

                    double right = bestX + bestVariant.MaxX;
                    double top = bestY + bestVariant.MaxY;
                    if (right > curMaxX) curMaxX = right;
                    if (top > curMaxY) curMaxY = top;
                }
                else
                {
                    unplaced.Add(pIdx);
                }
            }

            var eval = new LayoutEvaluation
            {
                PlacedCount = placed.Count,
                Mode = mode,
                Order = order,
                Placed = placed,
                UnplacedIndices = unplaced
            };
            RecomputeMetrics(eval, margin);
            return eval;
        }

        private static void RecomputeMetrics(LayoutEvaluation eval, double margin)
        {
            if (eval.Placed.Count == 0)
            {
                eval.UsedMaxX = margin;
                eval.UsedMaxY = margin;
                eval.UsedArea = 0;
                eval.UsedPerimeter = 0;
                eval.PlacedCount = 0;
                return;
            }

            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;

            foreach (var p in eval.Placed)
            {
                double x0 = p.X + p.Variant.MinX;
                double y0 = p.Y + p.Variant.MinY;
                double x1 = p.X + p.Variant.MaxX;
                double y1 = p.Y + p.Variant.MaxY;
                if (x0 < minX) minX = x0;
                if (y0 < minY) minY = y0;
                if (x1 > maxX) maxX = x1;
                if (y1 > maxY) maxY = y1;
            }

            double w = Math.Max(0, maxX - minX);
            double h = Math.Max(0, maxY - minY);
            eval.PlacedCount = eval.Placed.Count;
            eval.UsedMaxX = maxX;
            eval.UsedMaxY = maxY;
            eval.UsedArea = w * h;
            eval.UsedPerimeter = w + h;
        }

        private void UpdateUtilizationAndBounds(LayoutEvaluation best, List<PartSpec> parts, double margin)
        {
            if (best.Placed.Count == 0)
            {
                Utilization = 0;
                LastUsedBounds = null;
                return;
            }

            double minX = double.MaxValue, minY = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue;
            double totalPartArea = 0;

            foreach (var p in best.Placed)
            {
                double x0 = p.X + p.Variant.MinX;
                double y0 = p.Y + p.Variant.MinY;
                double x1 = p.X + p.Variant.MaxX;
                double y1 = p.Y + p.Variant.MaxY;
                if (x0 < minX) minX = x0;
                if (y0 < minY) minY = y0;
                if (x1 > maxX) maxX = x1;
                if (y1 > maxY) maxY = y1;
                totalPartArea += parts[p.PartIndex].MaterialArea;
            }

            LastUsedBounds = new PolygonBounds(minX, minY, maxX, maxY);
            double boxArea = LastUsedBounds.Width * LastUsedBounds.Height;
            Utilization = boxArea > 1e-9 ? Math.Min(100.0, 100.0 * totalPartArea / boxArea) : 0.0;
        }

        private void NotifyBestLayout(LayoutEvaluation best, List<PartSpec> parts, bool emitPerPart)
        {
            if (OnLayoutImproved == null && (!emitPerPart || OnPartPlaced == null))
                return;

            var polys = new List<Polygon>(best.Placed.Count);
            foreach (var p in best.Placed)
            {
                var wp = p.Variant.LocalPolygon.Translate(p.X, p.Y);
                polys.Add(wp);
                if (emitPerPart)
                    OnPartPlaced?.Invoke(wp);
            }

            OnLayoutImproved?.Invoke(polys, Utilization);
        }

        private static double ComputeMaterialArea(Polygon poly)
        {
            double area = poly.Area;
            foreach (var h in poly.Holes) area = Math.Max(0, area - h.Area);
            foreach (var c in poly.Children) area += ComputeMaterialArea(c);
            return area;
        }

        private static double ComputePerimeter(Polygon poly)
        {
            double p = 0;
            int n = poly.Points.Count;
            for (int i = 0; i < n; i++) p += poly.Points[i].DistanceTo(poly.Points[(i + 1) % n]);
            foreach (var c in poly.Children) p += ComputePerimeter(c);
            return p;
        }

        private static string ComputeShapeSignature(Polygon centeredPoly)
        {
            var pts = CollectAllPointsForSignature(centeredPoly);
            return string.Join(";", pts.Select(p => $"{p.X:F2},{p.Y:F2}"));
        }

        private static string ComputeNormalizedRotationSignature(Polygon rotatedPoly)
        {
            double minX = rotatedPoly.Bounds.MinX;
            double minY = rotatedPoly.Bounds.MinY;
            var shifted = rotatedPoly.Points
                .Select(p => $"{Math.Round(p.X - minX, 2):F2},{Math.Round(p.Y - minY, 2):F2}")
                .ToArray();

            string outerSig = CanonicalCyclicJoin(shifted);
            if (rotatedPoly.Children.Count == 0 && rotatedPoly.Holes.Count == 0)
                return outerSig;

            var childSigs = rotatedPoly.Children
                .Select(c =>
                {
                    var cs = c.Points.Select(p => $"{Math.Round(p.X - minX, 2):F2},{Math.Round(p.Y - minY, 2):F2}").ToArray();
                    return CanonicalCyclicJoin(cs);
                })
                .OrderBy(s => s, StringComparer.Ordinal);

            var holeSigs = rotatedPoly.Holes
                .Select(h =>
                {
                    var hs = h.Points.Select(p => $"{Math.Round(p.X - minX, 2):F2},{Math.Round(p.Y - minY, 2):F2}").ToArray();
                    return CanonicalCyclicJoin(hs);
                })
                .OrderBy(s => s, StringComparer.Ordinal);

            return $"{outerSig}|C:{string.Join("/", childSigs)}|H:{string.Join("/", holeSigs)}";
        }

        private static string CanonicalCyclicJoin(string[] tokens)
        {
            int n = tokens.Length;
            if (n == 0) return string.Empty;
            if (n == 1) return tokens[0];

            int bestStart = 0;
            for (int start = 1; start < n; start++)
            {
                for (int offset = 0; offset < n; offset++)
                {
                    int cmp = string.CompareOrdinal(tokens[(start + offset) % n], tokens[(bestStart + offset) % n]);
                    if (cmp < 0)
                    {
                        bestStart = start;
                        break;
                    }
                    if (cmp > 0) break;
                }
            }

            var ordered = new string[n];
            for (int i = 0; i < n; i++) ordered[i] = tokens[(bestStart + i) % n];
            return string.Join(";", ordered);
        }

        private static List<PointD> CollectAllPointsForSignature(Polygon poly)
        {
            var pts = new List<PointD>(poly.Points);
            foreach (var h in poly.Holes) pts.AddRange(h.Points);
            foreach (var c in poly.Children) pts.AddRange(CollectAllPointsForSignature(c));
            return pts;
        }

        private Polygon? ConvertToPolygon(LaserObject obj)
        {
            if (obj == null) return null;

            var points = new List<PointD>();

            if (obj is LaserPath path)
            {
                using var mat = new System.Drawing.Drawing2D.Matrix();
                float cx = obj.Position.X + obj.Size.Width / 2f;
                float cy = obj.Position.Y + obj.Size.Height / 2f;
                mat.RotateAt(obj.Rotation, new PointF(cx, cy));

                var pts = path.Points.ToArray();
                if (pts.Length > 0)
                {
                    mat.TransformPoints(pts);
                    foreach (var p in pts) points.Add(new PointD(p.X, p.Y));
                }
            }
            else if (obj is LaserBezier bez)
            {
                if (bez.Points.Count < 4) return null;

                var bakedCtrl = bez.Points.ToArray();
                if (Math.Abs(bez.Rotation) > 1e-6f)
                {
                    using var mat = new System.Drawing.Drawing2D.Matrix();
                    float cx = bez.Position.X + bez.Size.Width / 2f;
                    float cy = bez.Position.Y + bez.Size.Height / 2f;
                    mat.RotateAt(bez.Rotation, new PointF(cx, cy));
                    mat.TransformPoints(bakedCtrl);
                }

                const int stepsPerSpan = 12;
                int spanCount = (bakedCtrl.Length - 1) / 3;
                for (int s = 0; s < spanCount; s++)
                {
                    var p0 = bakedCtrl[s * 3];
                    var p1 = bakedCtrl[s * 3 + 1];
                    var p2 = bakedCtrl[s * 3 + 2];
                    var p3 = bakedCtrl[s * 3 + 3];

                    int startStep = s == 0 ? 0 : 1;
                    for (int k = startStep; k <= stepsPerSpan; k++)
                    {
                        double t = k / (double)stepsPerSpan;
                        double u = 1.0 - t;
                        double x = u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X;
                        double y = u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y;
                        points.Add(new PointD(x, y));
                    }
                }
            }
            else if (obj is LaserRectangle rect)
            {
                float x = rect.Position.X;
                float y = rect.Position.Y;
                float w = rect.Size.Width;
                float h = rect.Size.Height;

                var corners = new PointF[]
                {
                    new PointF(x, y),
                    new PointF(x + w, y),
                    new PointF(x + w, y + h),
                    new PointF(x, y + h)
                };

                using var mat = new System.Drawing.Drawing2D.Matrix();
                float cx = x + w / 2f;
                float cy = y + h / 2f;
                mat.RotateAt(rect.Rotation, new PointF(cx, cy));
                mat.TransformPoints(corners);

                foreach (var p in corners) points.Add(new PointD(p.X, p.Y));
            }
            else if (obj is LaserCircle circ)
            {
                const int segs = 32;
                float rx = circ.Size.Width / 2f;
                float ry = circ.Size.Height / 2f;
                float cx = circ.Position.X + rx;
                float cy = circ.Position.Y + ry;

                using var mat = new System.Drawing.Drawing2D.Matrix();
                mat.RotateAt(circ.Rotation, new PointF(cx, cy));

                var polyPts = new PointF[segs];
                for (int i = 0; i < segs; i++)
                {
                    double ang = i * 2 * Math.PI / segs;
                    polyPts[i] = new PointF(
                        cx + rx * (float)Math.Cos(ang),
                        cy + ry * (float)Math.Sin(ang));
                }
                mat.TransformPoints(polyPts);
                foreach (var p in polyPts) points.Add(new PointD(p.X, p.Y));
            }
            else if (obj is LaserGroup group)
            {
                var allChildren = new List<Polygon>();
                using var identity = new System.Drawing.Drawing2D.Matrix();
                CollectPolygons(group, identity, allChildren);

                if (allChildren.Count == 0) return null;

                allChildren.Sort((a, b) => b.Area.CompareTo(a.Area));

                var primary = allChildren[0];
                var keptChildren = new List<Polygon>();
                var keptHoles = new List<Polygon>();

                for (int i = 1; i < allChildren.Count; i++)
                {
                    var candidate = allChildren[i];
                    if (!GeometryHelpers.IsPolygonInside(candidate, primary))
                    {
                        keptChildren.Add(candidate);
                    }
                    else if (AllowNestingInHoles && candidate.Points.Count >= 3 && candidate.Area > 1e-2)
                    {
                        keptHoles.Add(candidate);
                    }
                }

                primary.Children.AddRange(keptChildren);
                if (keptHoles.Count > 0) primary.Holes.AddRange(keptHoles);
                primary.Tag = obj;

                if (keptChildren.Count > 0) primary.RecomputeBounds();
                return primary;
            }
            else
            {
                float x = obj.Position.X;
                float y = obj.Position.Y;
                float w = obj.Size.Width;
                float h = obj.Size.Height;
                var corners = new PointF[]
                {
                    new PointF(x, y),
                    new PointF(x + w, y),
                    new PointF(x + w, y + h),
                    new PointF(x, y + h)
                };

                using var mat = new System.Drawing.Drawing2D.Matrix();
                float cx = x + w / 2f;
                float cy = y + h / 2f;
                mat.RotateAt(obj.Rotation, new PointF(cx, cy));
                mat.TransformPoints(corners);
                foreach (var p in corners) points.Add(new PointD(p.X, p.Y));
            }

            var cleaned = PolygonDecomposer.CleanPolygon(points);
            return cleaned.Count > 2 ? new Polygon(cleaned) { Tag = obj } : null;
        }

        private void CollectPolygons(LaserObject obj, System.Drawing.Drawing2D.Matrix parentMat, List<Polygon> collector)
        {
            if (obj is LaserGroup group)
            {
                var children = group.Rotation != 0
                    ? (IEnumerable<LaserObject>)LaserGroup.CreateRotatedChildren(group)
                    : group.Children;
                foreach (var child in children)
                {
                    CollectPolygons(child, parentMat, collector);
                }
            }
            else
            {
                var poly = ConvertToPolygon(obj);
                if (poly != null && poly.Points.Count > 2)
                {
                    collector.Add(poly);
                }
            }
        }
    }
}
