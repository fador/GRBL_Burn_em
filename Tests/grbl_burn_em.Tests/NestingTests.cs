using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using grbl_burn_em.Data;
using grbl_burn_em.Data.Generators;
using grbl_burn_em.Data.Geometry;
using grbl_burn_em.Forms;

namespace grbl_burn_em.Tests
{
    public class NestingTests
    {
        private static NestingManager CreateManager(float w, float h, double theta = 45, double spacing = 0, double margin = 0, bool allowHoles = false)
        {
            return new NestingManager
            {
                SheetSize = new SizeF(w, h),
                Theta = theta,
                PartSpacing = spacing,
                SheetMargin = margin,
                AllowNestingInHoles = allowHoles,
                OptimizationIterations = 25,
                MaxTimeSeconds = 5.0
            };
        }

        private static LaserPath MakeRightTriangle(float w, float h, string name = "Tri")
        {
            var p = new LaserPath { Name = name };
            p.Points.AddRange(new[]
            {
                new PointF(0, 0),
                new PointF(w, 0),
                new PointF(0, h),
                new PointF(0, 0)
            });
            p.UpdateBounds();
            return p;
        }

        private static LaserPath MakeLShape(float outerW, float outerH, float legW, float legH, string name = "LShape")
        {
            var p = new LaserPath { Name = name };
            p.Points.AddRange(new[]
            {
                new PointF(0, 0),
                new PointF(outerW, 0),
                new PointF(outerW, legH),
                new PointF(legW, legH),
                new PointF(legW, outerH),
                new PointF(0, outerH),
                new PointF(0, 0)
            });
            p.UpdateBounds();
            return p;
        }

        private static void AssertNoOverlaps(IReadOnlyList<NestingManager.NestingResult> results, double minClearance = 0)
        {
            for (int i = 0; i < results.Count; i++)
            {
                for (int j = i + 1; j < results.Count; j++)
                {
                    bool intersect = GeometryHelpers.DoPolygonsIntersect(results[i].PlacedPolygon, results[j].PlacedPolygon);
                    Assert.False(intersect, $"Polygons {i} ({results[i].OriginalObject.Name}) and {j} ({results[j].OriginalObject.Name}) intersect!");

                    if (minClearance > 0)
                    {
                        double dist = GeometryHelpers.MinDistanceBetweenPolygons(results[i].PlacedPolygon, results[j].PlacedPolygon);
                        // 12-gon circumscribed spacing disk ensures >= minClearance everywhere
                        Assert.True(dist >= minClearance - 0.15,
                            $"Distance {dist:F3} mm between part {i} and {j} is less than requested spacing {minClearance} mm");
                    }
                }
            }
        }

        [Fact]
        public async Task TestParallelNesting_SimpleRects()
        {
            // Arrange
            var nesting = NestingManager.Instance;
            nesting.SheetSize = new SizeF(100, 100);
            nesting.PartSpacing = 0;
            nesting.SheetMargin = 0;
            nesting.Theta = 45;
            nesting.AllowNestingInHoles = false;

            var objects = new List<LaserObject>();
            for (int i = 0; i < 3; i++)
            {
                objects.Add(new LaserRectangle
                {
                    Name = $"Rect{i}",
                    Position = new PointF(0, 0),
                    Size = new SizeF(20, 10),
                    Rotation = 0
                });
            }

            // Act
            var results = await nesting.RunNesting(objects, CancellationToken.None);

            // Assert
            Assert.Equal(3, results.Count);
            foreach (var r in results)
            {
                Assert.NotNull(r.OriginalObject);
                Assert.True(r.IsPlaced);
            }
            AssertNoOverlaps(results);
        }

        [Fact]
        public async Task TestNesting_Rotation()
        {
            var nesting = NestingManager.Instance;
            nesting.SheetSize = new SizeF(100, 100);
            nesting.PartSpacing = 0;
            nesting.SheetMargin = 0;
            nesting.Theta = 45;

            var obj = new LaserRectangle
            {
                Name = "RotRect",
                Position = new PointF(0, 0),
                Size = new SizeF(50, 10),
                Rotation = 45
            };

            var results = await nesting.RunNesting(new List<LaserObject> { obj }, CancellationToken.None);
            Assert.Single(results);
            Assert.NotNull(results[0].PlacedPolygon);
            Assert.True(results[0].IsPlaced);
        }

        [Fact]
        public async Task TestExactRectPacking_100PercentUtilization()
        {
            // Four 50x25 rectangles must pack cleanly into a 100x50 sheet at ~100% utilization
            var manager = CreateManager(100, 50, theta: 90);
            var objects = new List<LaserObject>();
            for (int i = 0; i < 4; i++)
            {
                objects.Add(new LaserRectangle
                {
                    Name = $"ExactRect{i}",
                    Position = new PointF(200 + i * 10, 300),
                    Size = new SizeF(50, 25),
                    Rotation = i % 2 == 0 ? 0f : 90f
                });
            }

            var results = await manager.RunNesting(objects, CancellationToken.None);

            Assert.Equal(4, results.Count);
            Assert.All(results, r => Assert.True(r.IsPlaced));
            AssertNoOverlaps(results);
            Assert.NotNull(manager.LastUsedBounds);
            Assert.True(manager.Utilization >= 99.5, $"Expected ~100% utilization, got {manager.Utilization:F2}%");
        }

        [Fact]
        public async Task TestInterlockingRightTriangles_HighUtilization()
        {
            // Two 40x40 right triangles should rotate 180 deg and lock hypotenuse-to-hypotenuse into ~40x40
            var manager = CreateManager(120, 120, theta: 90);
            var objects = new List<LaserObject>
            {
                MakeRightTriangle(40, 40, "Tri1"),
                MakeRightTriangle(40, 40, "Tri2")
            };

            var results = await manager.RunNesting(objects, CancellationToken.None);

            Assert.Equal(2, results.Count);
            Assert.All(results, r => Assert.True(r.IsPlaced));
            AssertNoOverlaps(results);
            Assert.True(manager.Utilization > 85.0, $"Expected hypotenuse interlocking (>85% util), got {manager.Utilization:F2}%");
        }

        [Fact]
        public async Task TestInterlockingConcaveLShapes_PacksInsidePocket()
        {
            // Two L-shapes of 60x60 with 20mm arm thickness interlock cleanly (Area = 2000 each -> 4000 total inside <5000 bbox)
            var manager = CreateManager(150, 150, theta: 90);
            var objects = new List<LaserObject>
            {
                MakeLShape(60, 60, 20, 20, "L1"),
                MakeLShape(60, 60, 20, 20, "L2")
            };

            var results = await manager.RunNesting(objects, CancellationToken.None);

            Assert.Equal(2, results.Count);
            Assert.All(results, r => Assert.True(r.IsPlaced));
            AssertNoOverlaps(results);
            Assert.True(manager.Utilization >= 80.0, $"Expected concave pocket interlocking (>=80% util), got {manager.Utilization:F2}%");
        }

        [Fact]
        public async Task TestPartSpacingAndSheetMargin_StrictlyEnforced()
        {
            double spacing = 3.0;
            double margin = 5.0;
            var manager = CreateManager(150, 150, theta: 90, spacing: spacing, margin: margin);
            var objects = new List<LaserObject>();
            for (int i = 0; i < 6; i++)
            {
                objects.Add(new LaserRectangle
                {
                    Name = $"Spaced{i}",
                    Position = new PointF(0, 0),
                    Size = new SizeF(30, 20)
                });
            }

            var results = await manager.RunNesting(objects, CancellationToken.None);

            Assert.Equal(6, results.Count);
            foreach (var r in results)
            {
                Assert.True(r.IsPlaced);
                var b = r.PlacedPolygon.Bounds;
                Assert.True(b.MinX >= margin - 1e-4, $"MinX {b.MinX} violated margin {margin}");
                Assert.True(b.MinY >= margin - 1e-4, $"MinY {b.MinY} violated margin {margin}");
                Assert.True(b.MaxX <= 150 - margin + 1e-4, $"MaxX {b.MaxX} violated sheet margin");
                Assert.True(b.MaxY <= 150 - margin + 1e-4, $"MaxY {b.MaxY} violated sheet margin");
            }
            AssertNoOverlaps(results, minClearance: spacing);
        }

        [Fact]
        public async Task TestNestingInHoles_PlacesSmallPartInsideHollowGroup()
        {
            // Outer 80x80 frame with 50x50 centered hole + a 20x20 square that fits right inside the hole
            var outer = new LaserRectangle { Name = "FrameOuter", Position = new PointF(0, 0), Size = new SizeF(80, 80) };
            var hole = new LaserRectangle { Name = "FrameHole", Position = new PointF(15, 15), Size = new SizeF(50, 50) };
            var frameGroup = new LaserGroup { Name = "HollowFrame" };
            frameGroup.Children.Add(outer);
            frameGroup.Children.Add(hole);
            frameGroup.UpdateBounds();

            var smallPart = new LaserRectangle { Name = "InnerSquare", Position = new PointF(100, 0), Size = new SizeF(20, 20) };

            var manager = CreateManager(100, 85, theta: 90, spacing: 0, margin: 0, allowHoles: true);
            var results = await manager.RunNesting(new List<LaserObject> { frameGroup, smallPart }, CancellationToken.None);

            Assert.Equal(2, results.Count);
            Assert.All(results, r => Assert.True(r.IsPlaced));
            AssertNoOverlaps(results);

            // Because sheet is 100x85 and 80+20=100, nesting the 20x20 inside the 50x50 hole allows Total Used Width = 80mm!
            Assert.NotNull(manager.LastUsedBounds);
            Assert.True(manager.LastUsedBounds!.Width <= 80.5, $"Expected inner part nested inside 80x80 frame hole, got used width {manager.LastUsedBounds.Width:F2}");
            Assert.True(manager.LastUsedBounds!.Height <= 80.5, $"Expected used height <= 80, got {manager.LastUsedBounds.Height:F2}");
        }

        [Fact]
        public async Task TestMixedIrregularBenchmark_FastAndZeroOverlap()
        {
            var bez = new LaserBezier { Name = "BezArch" };
            bez.Points.AddRange(new[]
            {
                new PointF(0, 0), new PointF(0, 35), new PointF(40, 35), new PointF(40, 0),
                new PointF(40, -10), new PointF(0, -10), new PointF(0, 0)
            });
            bez.UpdateBounds();

            var objects = new List<LaserObject>
            {
                new LaserRectangle { Name = "BigRect", Position = new PointF(0, 0), Size = new SizeF(70, 30) },
                MakeLShape(55, 55, 18, 18, "L1"),
                MakeLShape(55, 55, 18, 18, "L2"),
                MakeRightTriangle(45, 45, "T1"),
                MakeRightTriangle(45, 45, "T2"),
                new LaserCircle { Name = "C1", Position = new PointF(0, 0), Size = new SizeF(32, 32) },
                new LaserCircle { Name = "C2", Position = new PointF(0, 0), Size = new SizeF(24, 24) },
                new LaserRectangle { Name = "Bar1", Position = new PointF(0, 0), Size = new SizeF(60, 14) },
                new LaserRectangle { Name = "Bar2", Position = new PointF(0, 0), Size = new SizeF(40, 18) },
                bez
            };

            var sw = Stopwatch.StartNew();
            var manager = CreateManager(250, 200, theta: 45, spacing: 1.0, margin: 2.0);
            var results = await manager.RunNesting(objects, CancellationToken.None);
            sw.Stop();

            Assert.Equal(objects.Count, results.Count);
            Assert.All(results, r => Assert.True(r.IsPlaced));
            AssertNoOverlaps(results, minClearance: 1.0);
            Assert.True(sw.Elapsed.TotalSeconds < 6.0, $"Benchmark took too long: {sw.Elapsed.TotalSeconds:F2}s");
            Assert.True(manager.Utilization > 55.0, $"Expected >55% utilization on mixed shapes, got {manager.Utilization:F2}%");
        }

        [Fact]
        public async Task TestTransformFidelity_ApplyCommandMatchesPlacedPolygonAndUndoesCleanly()
        {
            var rect = new LaserRectangle
            {
                Name = "PreRotRect",
                Position = new PointF(20, 30),
                Size = new SizeF(60, 20),
                Rotation = 30f
            };
            var tri = MakeRightTriangle(40, 40, "TriPath");
            var groupRect = new LaserRectangle { Name = "GrpR", Position = new PointF(100, 100), Size = new SizeF(40, 15) };
            var groupCirc = new LaserCircle { Name = "GrpC", Position = new PointF(140, 100), Size = new SizeF(20, 20) };
            var grp = new LaserGroup { Name = "PairGroup" };
            grp.Children.Add(groupRect);
            grp.Children.Add(groupCirc);
            grp.UpdateBounds();

            var origRectPos = rect.Position;
            var origRectRot = rect.Rotation;
            var origTriPts = new List<PointF>(tri.Points);
            var origGrpRPos = groupRect.Position;

            var manager = CreateManager(200, 200, theta: 90);
            var results = await manager.RunNesting(new List<LaserObject> { rect, tri, grp }, CancellationToken.None);

            Assert.Equal(3, results.Count);
            var cmd = NestingForm.BuildApplyCommand(results);
            cmd.Execute();

            // Verify transformed object bounds match PlacedPolygon bounds within 0.05 mm
            var rectRes = results.Single(r => r.OriginalObject == rect);
            var actualRectBounds = rect.GetBounds();
            var expectedRectBounds = rectRes.PlacedPolygon.Bounds;
            Assert.InRange(actualRectBounds.Left, expectedRectBounds.MinX - 0.1, expectedRectBounds.MinX + 0.1);
            Assert.InRange(actualRectBounds.Top, expectedRectBounds.MinY - 0.1, expectedRectBounds.MinY + 0.1);
            Assert.InRange(actualRectBounds.Right, expectedRectBounds.MaxX - 0.1, expectedRectBounds.MaxX + 0.1);
            Assert.InRange(actualRectBounds.Bottom, expectedRectBounds.MaxY - 0.1, expectedRectBounds.MaxY + 0.1);

            var triRes = results.Single(r => r.OriginalObject == tri);
            Assert.Equal(0f, tri.Rotation);
            for (int i = 0; i < tri.Points.Count; i++)
            {
                // CleanPolygon removes closing duplicate vertex if present; compare first N vertices against PlacedPolygon
                if (i < triRes.PlacedPolygon.Points.Count)
                {
                    Assert.InRange(tri.Points[i].X, triRes.PlacedPolygon.Points[i].X - 0.05, triRes.PlacedPolygon.Points[i].X + 0.05);
                    Assert.InRange(tri.Points[i].Y, triRes.PlacedPolygon.Points[i].Y - 0.05, triRes.PlacedPolygon.Points[i].Y + 0.05);
                }
            }

            // Undo must restore exact original positions & rotations
            cmd.Undo();
            Assert.Equal(origRectPos, rect.Position);
            Assert.Equal(origRectRot, rect.Rotation);
            Assert.Equal(origTriPts, tri.Points);
            Assert.Equal(origGrpRPos, groupRect.Position);
        }

        [Fact]
        public async Task TestHighVertexSerratedParts_35PartsFastAndZeroOverlap()
        {
            // Stress test: 35 distinct curved + serrated concave parts (~400 vertices each)
            var objects = new List<LaserObject>();
            for (int p = 0; p < 35; p++)
            {
                var lp = new LaserPath { Name = $"Serrated_{p}" };
                int segs = 360;
                double rx = 18.0 + (p % 7) * 3.0;
                double ry = 12.0 + (p % 5) * 2.5;
                for (int i = 0; i < segs; i++)
                {
                    double a = i * 2.0 * Math.PI / segs;
                    double rMod = (i % 18 < 6) ? 0.65 : 1.0; // Deep periodic notches
                    lp.Points.Add(new PointF((float)(rx * rMod * Math.Cos(a)), (float)(ry * rMod * Math.Sin(a))));
                }
                lp.Points.Add(lp.Points[0]);
                lp.UpdateBounds();
                objects.Add(lp);
            }

            var sw = Stopwatch.StartNew();
            var manager = new NestingManager
            {
                SheetSize = new SizeF(800, 600),
                Theta = 45,
                OptimizationIterations = 15,
                MaxTimeSeconds = 6.0
            };
            var results = await manager.RunNesting(objects, CancellationToken.None);
            sw.Stop();

            Assert.Equal(35, results.Count);
            Assert.All(results, r => Assert.True(r.IsPlaced));
            AssertNoOverlaps(results);
            Assert.True(sw.Elapsed.TotalSeconds < 8.0, $"High-vertex 35-part nesting took too long: {sw.Elapsed.TotalSeconds:F2}s");
        }

        [Fact]
        public async Task TestTrex3mmSvg_DoesNotHangAndPacksCleanlyWithoutOverlap()
        {
            string svgPath = @"G:\backup\comgo_z1_pro\laser_cut_files\trex-3mm.svg";
            if (!System.IO.File.Exists(svgPath)) return;

            var objects = SvgImporter.Import(svgPath);
            Assert.Equal(35, objects.Count);

            var sw = Stopwatch.StartNew();
            var manager = new NestingManager
            {
                SheetSize = new SizeF(800, 600),
                Theta = 45,
                PartSpacing = 0.5,
                SheetMargin = 2.0,
                OptimizationIterations = 20,
                MaxTimeSeconds = 6.0
            };

            var results = await manager.RunNesting(objects, CancellationToken.None);
            sw.Stop();

            Assert.Equal(objects.Count, results.Count);
            Assert.All(results, r => Assert.True(r.IsPlaced));
            AssertNoOverlaps(results, minClearance: 0.4);
            Assert.True(sw.Elapsed.TotalSeconds < 10.0, $"trex-3mm.svg nesting took too long: {sw.Elapsed.TotalSeconds:F2}s");
        }

        [Fact]
        public async Task TestProgressAndLiveRenderCallbacks_FireIncrementally()
        {
            var objects = new List<LaserObject>
            {
                new LaserRectangle { Name = "R1", Size = new SizeF(40, 20) },
                new LaserRectangle { Name = "R2", Size = new SizeF(30, 25) },
                MakeRightTriangle(35, 35, "T1"),
                MakeRightTriangle(35, 35, "T2"),
                MakeLShape(45, 45, 15, 15, "L1"),
                new LaserCircle { Name = "C1", Size = new SizeF(25, 25) },
                new LaserRectangle { Name = "R3", Size = new SizeF(20, 15) },
                new LaserRectangle { Name = "R4", Size = new SizeF(25, 10) }
            };

            var manager = CreateManager(200, 200, theta: 90);
            int partPlacedCalls = 0;
            int layoutImprovedCalls = 0;
            double lastUtil = 0;
            var progressValues = new List<int>();
            var statuses = new List<string>();
            object gate = new object();

            manager.OnPartPlaced += _ => { Interlocked.Increment(ref partPlacedCalls); };
            manager.OnLayoutImproved += (_, u) => { lock (gate) { layoutImprovedCalls++; lastUtil = u; } };
            manager.ProgressChanged += (a, _) => { lock (gate) { progressValues.Add(a); } };
            manager.StatusChanged += s => { lock (gate) { statuses.Add(s); } };

            var results = await manager.RunNesting(objects, CancellationToken.None);

            Assert.Equal(objects.Count, results.Count);
            Assert.All(results, r => Assert.True(r.IsPlaced));
            Assert.Equal(objects.Count, partPlacedCalls);
            Assert.True(layoutImprovedCalls >= 1);
            Assert.True(lastUtil > 0);
            Assert.True(progressValues.Distinct().Count() >= 4, "Expected granular progress steps");
            Assert.Equal(100, progressValues.Last());
            Assert.NotEmpty(statuses);
            Assert.Contains(statuses, s => s.Contains("Initial pass"));
        }

        [Fact]
        public async Task TestEarlyCancellation_ReturnsBestSoFarLayout()
        {
            var objects = new List<LaserObject>();
            for (int i = 0; i < 8; i++)
            {
                objects.Add(new LaserRectangle
                {
                    Name = $"EarlyRect{i}",
                    Size = new SizeF(20 + (i % 3) * 5, 15 + (i % 2) * 5)
                });
            }

            var manager = new NestingManager
            {
                SheetSize = new SizeF(200, 200),
                Theta = 45,
                OptimizationIterations = 50,
                MaxTimeSeconds = 10.0
            };

            using var cts = new CancellationTokenSource();
            manager.OnLayoutImproved += (_, _) => cts.Cancel(); // Cancel immediately after Seed #0 completes

            var results = await manager.RunNesting(objects, cts.Token);

            Assert.True(cts.IsCancellationRequested);
            Assert.Equal(objects.Count, results.Count);
            Assert.All(results, r => Assert.True(r.IsPlaced));
            AssertNoOverlaps(results);
        }
    }
}
