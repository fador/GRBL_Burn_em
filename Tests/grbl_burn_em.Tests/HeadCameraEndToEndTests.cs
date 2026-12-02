/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading.Tasks;
using Emgu.CV;
using Emgu.CV.Aruco;
using grbl_burn_em.Data;
using grbl_burn_em.Forms;
using grbl_burn_em_emulator;
using Xunit;

namespace grbl_burn_em.Tests;

[Collection("Emulator")]
public class HeadCameraEndToEndTests
{
    private const float BedScale = 1.5f;
    private const float WorkAreaW = 400f;
    private const float WorkAreaH = 400f;

    private static CharucoBoardConfig AppBoardConfig(int squares = 5, float sizeMm = 120f)
    {
        float sq = sizeMm / squares;
        return new CharucoBoardConfig
        {
            DictionaryName = "DICT_4X4_50",
            SquaresX = squares,
            SquaresY = squares,
            SquareLengthMm = sq,
            MarkerLengthMm = sq * 0.7f
        };
    }

    private static void DrawRedTarget(Bitmap bed, float cncCenterX, float cncCenterY, float sizeMm = 14f)
    {
        var tl = EmulatorBoardRenderer.CncToBedPixel(
            new PointF(cncCenterX - sizeMm / 2f, cncCenterY + sizeMm / 2f),
            BedScale, bed.Height);
        float pxSize = sizeMm * BedScale;
        using var g = Graphics.FromImage(bed);
        using var brush = new SolidBrush(Color.FromArgb(255, 220, 0, 0));
        g.FillRectangle(brush, tl.X, tl.Y, pxSize, pxSize);
    }

    private static PointF? FindRedCentroidWorld(Bitmap worldCanvas, float worldPxPerMm, RectangleF searchWorldBox)
    {
        int x0 = Math.Max(0, (int)Math.Floor(searchWorldBox.Left * worldPxPerMm));
        int x1 = Math.Min(worldCanvas.Width - 1, (int)Math.Ceiling(searchWorldBox.Right * worldPxPerMm));
        int y0 = Math.Max(0, worldCanvas.Height - 1 - (int)Math.Ceiling(searchWorldBox.Bottom * worldPxPerMm));
        int y1 = Math.Min(worldCanvas.Height - 1, worldCanvas.Height - 1 - (int)Math.Floor(searchWorldBox.Top * worldPxPerMm));

        double sumX = 0, sumY = 0;
        int count = 0;

        for (int py = y0; py <= y1; py++)
        {
            float wy = (worldCanvas.Height - 1 - py) / worldPxPerMm;
            for (int px = x0; px <= x1; px++)
            {
                Color c = worldCanvas.GetPixel(px, py);
                if (c.A > 128 && c.R > 170 && c.G < 80 && c.B < 80)
                {
                    float wx = px / worldPxPerMm;
                    sumX += wx;
                    sumY += wy;
                    count++;
                }
            }
        }

        if (count == 0) return null;
        return new PointF((float)(sumX / count), (float)(sumY / count));
    }

    [Theory]
    [InlineData(false, 0f)]
    [InlineData(true, 0.15f)]
    public void FullHeadCameraWorkflow_CalibrateScanAndComposite_PlacesTargetsAccurately(bool simulateDistortion, float k1)
    {
        var cam = VirtualCamera.Instance;
        float origOx = cam.OffsetX, origOy = cam.OffsetY, origOz = cam.OffsetZ;
        float origFovW = cam.FovWidth, origFovH = cam.FovHeight;
        int origRx = cam.ResX, origRy = cam.ResY;
        bool origDist = cam.SimulateDistortion;
        float origK1 = cam.DistortionK1, origK2 = cam.DistortionK2;
        bool origCross = cam.DrawCrosshair;
        float origNoise = cam.NoiseLevel;
        float origX = EmulatorLogic.Instance.X, origY = EmulatorLogic.Instance.Y;

        try
        {
            cam.OffsetX = 50f;
            cam.OffsetY = -15f;
            cam.OffsetZ = 100f;
            cam.FovWidth = 120f;
            cam.FovHeight = 90f;
            cam.ResX = 1280;
            cam.ResY = 960;
            cam.SimulateDistortion = simulateDistortion;
            cam.DistortionK1 = k1;
            cam.DistortionK2 = 0f;
            cam.DrawCrosshair = false;
            cam.NoiseLevel = 0f;

            // 1. Setup emulator bed with ChArUco board at (50, 50) and two target parts
            //    placed across the work area at (260, 220) and (90, 310).
            using var bed = new Bitmap((int)(WorkAreaW * BedScale), (int)(WorkAreaH * BedScale));
            using (var g = Graphics.FromImage(bed)) g.Clear(Color.Beige);
            EmulatorBoardRenderer.DrawBoard(bed, BedScale, 50f, 50f, 5, 120f,
                new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_50));
            DrawRedTarget(bed, 260f, 220f);
            DrawRedTarget(bed, 90f, 310f);

            var engine = new CameraCalibrationEngine(AppBoardConfig());

            // 2. Lens calibration using views captured across the board (like LensCalibrationForm).
            //    Board center is (110, 110); with offset (50, -15), head is around (60, 125).
            var calibMats = new List<Mat>();
            CameraIntrinsics? intrinsics;
            try
            {
                foreach (var (hx, hy) in new[]
                {
                    (60f, 125f), (45f, 125f), (75f, 125f), (60f, 112f),
                    (60f, 138f), (45f, 112f), (75f, 138f), (52f, 135f)
                })
                {
                    EmulatorLogic.Instance.X = hx;
                    EmulatorLogic.Instance.Y = hy;
                    using var f = cam.Capture(bed, BedScale);
                    calibMats.Add(CameraCalibrationEngine.BitmapToMat(f));
                }

                intrinsics = engine.CalibrateLens(calibMats);
            }
            finally
            {
                foreach (var m in calibMats) m.Dispose();
            }

            Assert.NotNull(intrinsics);
            Assert.True(intrinsics!.IsValid);

            // 3. Head-mounted offset calibration at head = (70, 130).
            EmulatorLogic.Instance.X = 70f;
            EmulatorLogic.Instance.Y = 130f;
            (float offX, float offY, float offZ) offset;
            using (var offsetBmp = cam.Capture(bed, BedScale))
            using (var offsetMat = CameraCalibrationEngine.BitmapToMat(offsetBmp))
            {
                var scaled = CameraCalibrationEngine.ScaleIntrinsics(intrinsics, offsetMat.Width, offsetMat.Height);
                var pose = engine.SolveCameraPose(offsetMat, scaled);
                Assert.NotNull(pose);
                offset = CameraCalibrationEngine.ComputeHeadMountedOffset(
                    pose!.Value.rvec, pose.Value.tvec, 50f, 50f, 0f, machineX: 70f, machineY: 130f, boardHeightMm: 120f);
            }

            Assert.InRange(offset.offX, 46f, 54f);
            Assert.InRange(offset.offY, -19f, -11f);
            Assert.True(offset.offZ > 10f);

            // 4. Compute scan geometry & full-bed grid (like WorkspaceScanForm).
            var (fovW, fovH, shiftX, shiftY) = CameraCalibrationEngine.ComputeScanGeometry(
                intrinsics, offset.offZ, cam.ResX, cam.ResY);

            Assert.InRange(fovW, 110f, 130f);
            Assert.InRange(fovH, 82f, 98f);

            var gridPoints = WorkspaceScanForm.ComputeScanGridPoints(
                WorkAreaW, WorkAreaH, fovW, fovH, offset.offX, offset.offY, overlap: 0.2f);
            Assert.True(gridPoints.Count >= 16);

            // 5. Capture, undistort, feather, and composite onto a world-space canvas
            //    using the exact transform used by WorkbenchControl.DrawCameraBackground.
            const float worldPxPerMm = 2f;
            using var worldCanvas = new Bitmap((int)(WorkAreaW * worldPxPerMm), (int)(WorkAreaH * worldPxPerMm), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(worldCanvas))
            {
                g.Clear(Color.Transparent);
                g.ScaleTransform(worldPxPerMm, -worldPxPerMm);
                g.TranslateTransform(0, -WorkAreaH);

                foreach (var pt in gridPoints)
                {
                    EmulatorLogic.Instance.X = pt.X;
                    EmulatorLogic.Instance.Y = pt.Y;
                    using var raw = cam.Capture(bed, BedScale);
                    using var rawMat = CameraCalibrationEngine.BitmapToMat(raw);
                    var scaled = CameraCalibrationEngine.ScaleIntrinsics(intrinsics, raw.Width, raw.Height);
                    using var undMat = engine.UndistortImage(rawMat, scaled);
                    using var undBmp = CameraCalibrationEngine.MatToBitmap(undMat);
                    using var scanFrame = CameraCalibrationEngine.CreateScanFrame(undBmp, scaled);

                    float camWorldX = pt.X + offset.offX + shiftX;
                    float camWorldY = pt.Y + offset.offY + shiftY;
                    float x = camWorldX - fovW / 2f;
                    float y = camWorldY - fovH / 2f;

                    PointF[] destPoints =
                    {
                        new PointF(x, y + fovH),
                        new PointF(x + fovW, y + fovH),
                        new PointF(x, y)
                    };
                    g.DrawImage(scanFrame, destPoints,
                        new RectangleF(0, 0, scanFrame.Width, scanFrame.Height),
                        GraphicsUnit.Pixel);
                }
            }

            // 6. Verify both workpiece targets sit at their exact CNC world coordinates on the background.
            var found1 = FindRedCentroidWorld(worldCanvas, worldPxPerMm, new RectangleF(240, 200, 40, 40));
            var found2 = FindRedCentroidWorld(worldCanvas, worldPxPerMm, new RectangleF(70, 290, 40, 40));

            Assert.NotNull(found1);
            Assert.NotNull(found2);
            Assert.InRange(found1!.Value.X, 256.5f, 263.5f);
            Assert.InRange(found1.Value.Y, 216.5f, 223.5f);
            Assert.InRange(found2!.Value.X, 86.5f, 93.5f);
            Assert.InRange(found2.Value.Y, 306.5f, 313.5f);
        }
        finally
        {
            cam.OffsetX = origOx; cam.OffsetY = origOy; cam.OffsetZ = origOz;
            cam.FovWidth = origFovW; cam.FovHeight = origFovH;
            cam.ResX = origRx; cam.ResY = origRy;
            cam.SimulateDistortion = origDist;
            cam.DistortionK1 = origK1; cam.DistortionK2 = origK2;
            cam.DrawCrosshair = origCross;
            cam.NoiseLevel = origNoise;
            EmulatorLogic.Instance.X = origX;
            EmulatorLogic.Instance.Y = origY;
        }
    }

    [Fact]
    public void ComputeScanGeometry_ShiftY_MatchesTopDownCameraConvention()
    {
        // Principal point below center (cy = 500 > 480): in top-down orientation (image +Y = CNC -Y),
        // image center is above the optical axis (+Y in CNC), so shiftY is +2.5 mm.
        var intrinsics = new CameraIntrinsics
        {
            CameraMatrix = new[] { 800.0, 0, 700, 0, 800.0, 500, 0, 0, 1 },
            DistCoeffs = new double[5],
            CalibratedImageWidth = 1280,
            CalibratedImageHeight = 960
        };

        var geom = CameraCalibrationEngine.ComputeScanGeometry(intrinsics, 100f, 1280, 960);
        Assert.Equal(-7.5f, geom.shiftX, 2);
        Assert.Equal(2.5f, geom.shiftY, 2);
    }

    [Theory]
    [InlineData(false, 0f, 0f)]
    [InlineData(true, -0.3f, 0f)]
    [InlineData(true, 0.3f, 0f)]
    public void FullHeadCameraMosaic_WithDistortion_StitchesCleanStraightWorkareaPhoto(
        bool simulateDistortion, float k1, float k2)
    {
        var cam = VirtualCamera.Instance;
        float origOx = cam.OffsetX, origOy = cam.OffsetY, origOz = cam.OffsetZ;
        float origFovW = cam.FovWidth, origFovH = cam.FovHeight;
        int origRx = cam.ResX, origRy = cam.ResY;
        bool origDist = cam.SimulateDistortion;
        float origK1 = cam.DistortionK1, origK2 = cam.DistortionK2;
        bool origCross = cam.DrawCrosshair;
        float origNoise = cam.NoiseLevel;
        float origX = EmulatorLogic.Instance.X, origY = EmulatorLogic.Instance.Y;

        try
        {
            cam.OffsetX = 50f;
            cam.OffsetY = -15f;
            cam.OffsetZ = 100f;
            cam.FovWidth = 120f;
            cam.FovHeight = 90f;
            cam.ResX = 1280;
            cam.ResY = 960;
            cam.SimulateDistortion = simulateDistortion;
            cam.DistortionK1 = k1;
            cam.DistortionK2 = k2;
            cam.DrawCrosshair = false;
            cam.NoiseLevel = 0f;

            using var bed = new Bitmap((int)(WorkAreaW * BedScale), (int)(WorkAreaH * BedScale));
            using (var g = Graphics.FromImage(bed))
            {
                g.Clear(Color.Beige);

                // Full-bed straight blue reference lines across tile seams.
                using var blueBrush = new SolidBrush(Color.FromArgb(255, 0, 70, 220));
                // Horizontal line at CNC Y = 260 (X = 20..380)
                var hTl = EmulatorBoardRenderer.CncToBedPixel(new PointF(20f, 261.5f), BedScale, bed.Height);
                g.FillRectangle(blueBrush, hTl.X, hTl.Y, 360f * BedScale, 3f * BedScale);
                // Vertical line at CNC X = 230 (Y = 20..380)
                var vTl = EmulatorBoardRenderer.CncToBedPixel(new PointF(228.5f, 380f), BedScale, bed.Height);
                g.FillRectangle(blueBrush, vTl.X, vTl.Y, 3f * BedScale, 360f * BedScale);
            }

            EmulatorBoardRenderer.DrawBoard(bed, BedScale, 50f, 50f, 5, 120f,
                new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_50));
            DrawRedTarget(bed, 260f, 220f);
            DrawRedTarget(bed, 90f, 310f);
            DrawRedTarget(bed, 340f, 110f);

            var engine = new CameraCalibrationEngine(AppBoardConfig());

            // 1. Overlapping coplanar lens calibration (5x5 grid, 25mm step).
            var calibMats = new List<Mat>();
            CameraIntrinsics? intrinsics;
            try
            {
                for (int r = 0; r < 5; r++)
                {
                    for (int c = 0; c < 5; c++)
                    {
                        EmulatorLogic.Instance.X = 60f + (c - 2) * 25f;
                        EmulatorLogic.Instance.Y = 125f + (r - 2) * 25f;
                        using var f = cam.Capture(bed, BedScale);
                        calibMats.Add(CameraCalibrationEngine.BitmapToMat(f));
                    }
                }
                intrinsics = engine.CalibrateLens(calibMats);
            }
            finally
            {
                foreach (var m in calibMats) m.Dispose();
            }

            Assert.NotNull(intrinsics);
            Assert.True(intrinsics!.IsValid);

            // 2. Head-mounted offset calibration.
            EmulatorLogic.Instance.X = 70f;
            EmulatorLogic.Instance.Y = 130f;
            (float offX, float offY, float offZ) offset;
            using (var offsetBmp = cam.Capture(bed, BedScale))
            using (var offsetMat = CameraCalibrationEngine.BitmapToMat(offsetBmp))
            {
                var scaled = CameraCalibrationEngine.ScaleIntrinsics(intrinsics, offsetMat.Width, offsetMat.Height);
                var pose = engine.SolveCameraPose(offsetMat, scaled);
                Assert.NotNull(pose);
                offset = CameraCalibrationEngine.ComputeHeadMountedOffset(
                    pose!.Value.rvec, pose.Value.tvec, 50f, 50f, 0f, machineX: 70f, machineY: 130f, boardHeightMm: 120f);
            }

            // 3. Scan geometry + valid FOV scale (handles pincushion shrinking without gaps).
            var (fovW, fovH, shiftX, shiftY) = CameraCalibrationEngine.ComputeScanGeometry(
                intrinsics, offset.offZ, cam.ResX, cam.ResY);
            var (fracX, fracY) = CameraCalibrationEngine.ComputeValidFovScale(cam.ResX, cam.ResY, intrinsics);

            var gridPoints = WorkspaceScanForm.ComputeScanGridPoints(
                WorkAreaW, WorkAreaH, fovW * fracX, fovH * fracY, offset.offX, offset.offY, overlap: 0.2f);

            // 4. Composite via ScanMosaicBuilder (normalized weighted averaging).
            var bounds = new RectangleF(0f, 0f, WorkAreaW, WorkAreaH);
            var mosaic = new ScanMosaicBuilder(bounds, pixelsPerMm: 2f);

            foreach (var pt in gridPoints)
            {
                EmulatorLogic.Instance.X = pt.X;
                EmulatorLogic.Instance.Y = pt.Y;
                using var raw = cam.Capture(bed, BedScale);
                using var rawMat = CameraCalibrationEngine.BitmapToMat(raw);
                var scaled = CameraCalibrationEngine.ScaleIntrinsics(intrinsics, raw.Width, raw.Height);
                using var undMat = engine.UndistortImage(rawMat, scaled);
                using var undBmp = CameraCalibrationEngine.MatToBitmap(undMat);
                using var scanFrame = CameraCalibrationEngine.CreateScanFrame(undBmp, scaled);

                mosaic.AddFrame(scanFrame, pt.X + offset.offX + shiftX, pt.Y + offset.offY + shiftY, fovW, fovH);
            }

            using var composite = mosaic.RenderBitmap();

            // Helper: map CNC world (wx, wy) <-> mosaic pixel (mx, my)
            // Standard top-down orientation: mosaic row my=0 maps to bounds.Bottom (+Y), my=H-1 maps to bounds.Y (-Y).
            PointF? FindColorCentroidWorld(RectangleF box, Func<Color, bool> pred)
            {
                int x0 = Math.Max(0, (int)Math.Floor((box.Left - bounds.X) / bounds.Width * composite.Width));
                int x1 = Math.Min(composite.Width - 1, (int)Math.Ceiling((box.Right - bounds.X) / bounds.Width * composite.Width));
                int y0 = Math.Max(0, (int)Math.Floor((bounds.Bottom - box.Bottom) / bounds.Height * composite.Height));
                int y1 = Math.Min(composite.Height - 1, (int)Math.Ceiling((bounds.Bottom - box.Top) / bounds.Height * composite.Height));
                double sx = 0, sy = 0;
                int cnt = 0;
                for (int my = y0; my <= y1; my++)
                {
                    float wy = bounds.Bottom - (my + 0.5f) / composite.Height * bounds.Height;
                    for (int mx = x0; mx <= x1; mx++)
                    {
                        Color c = composite.GetPixel(mx, my);
                        if (c.A > 128 && pred(c))
                        {
                            float wx = bounds.X + (mx + 0.5f) / composite.Width * bounds.Width;
                            sx += wx; sy += wy; cnt++;
                        }
                    }
                }
                return cnt > 0 ? new PointF((float)(sx / cnt), (float)(sy / cnt)) : null;
            }

            bool IsRed(Color c) => c.R > 170 && c.G < 80 && c.B < 80;
            bool IsBlue(Color c) => c.B > 150 && c.R < 80;

            // Verify all 3 targets.
            foreach (var (tx, ty) in new[] { (260f, 220f), (90f, 310f), (340f, 110f) })
            {
                var found = FindColorCentroidWorld(new RectangleF(tx - 15f, ty - 15f, 30f, 30f), IsRed);
                Assert.NotNull(found);
                Assert.True(Math.Abs(found!.Value.X - tx) < 1.5f && Math.Abs(found.Value.Y - ty) < 1.5f,
                    $"k1={k1} target ({tx},{ty}): got ({found.Value.X:F2},{found.Value.Y:F2})");
            }

            // Verify straight horizontal blue line at Y = 260 across X = 30..370.
            for (float wx = 30f; wx <= 370f; wx += 15f)
            {
                var p = FindColorCentroidWorld(new RectangleF(wx - 2f, 250f, 4f, 20f), IsBlue);
                Assert.NotNull(p);
                Assert.True(Math.Abs(p!.Value.Y - 260f) < 1.5f,
                    $"k1={k1} H-line at X={wx}: expected Y=260, got {p.Value.Y:F2}");
            }

            // Verify straight vertical blue line at X = 230 across Y = 30..370.
            for (float wy = 30f; wy <= 370f; wy += 15f)
            {
                var p = FindColorCentroidWorld(new RectangleF(220f, wy - 2f, 20f, 4f), IsBlue);
                Assert.NotNull(p);
                Assert.True(Math.Abs(p!.Value.X - 230f) < 1.5f,
                    $"k1={k1} V-line at Y={wy}: expected X=230, got {p.Value.X:F2}");
            }

            // Verify 100% interior coverage (no gaps even with pincushion distortion).
            for (float wy = 10f; wy <= 390f; wy += 20f)
            {
                for (float wx = 10f; wx <= 390f; wx += 20f)
                {
                    int mx = Math.Clamp((int)(wx / WorkAreaW * composite.Width), 0, composite.Width - 1);
                    int my = Math.Clamp((int)((WorkAreaH - wy) / WorkAreaH * composite.Height), 0, composite.Height - 1);
                    Assert.Equal(255, composite.GetPixel(mx, my).A);
                }
            }

            // Verify uniform beige in empty areas (no black-border halos or overlap stripes).
            foreach (var (bx, by) in new[] { (300f, 300f), (300f, 350f), (350f, 300f) })
            {
                int mx = (int)(bx / WorkAreaW * composite.Width);
                int my = (int)((WorkAreaH - by) / WorkAreaH * composite.Height);
                Color c = composite.GetPixel(mx, my);
                Assert.True(c.R > 220 && c.G > 220 && c.B > 200,
                    $"k1={k1} seam/background artifact at ({bx},{by}): RGB=({c.R},{c.G},{c.B})");
            }
        }
        finally
        {
            cam.OffsetX = origOx; cam.OffsetY = origOy; cam.OffsetZ = origOz;
            cam.FovWidth = origFovW; cam.FovHeight = origFovH;
            cam.ResX = origRx; cam.ResY = origRy;
            cam.SimulateDistortion = origDist;
            cam.DistortionK1 = origK1; cam.DistortionK2 = origK2;
            cam.DrawCrosshair = origCross;
            cam.NoiseLevel = origNoise;
            EmulatorLogic.Instance.X = origX;
            EmulatorLogic.Instance.Y = origY;
        }
    }

    [Fact]
    public async Task EmulatorLogic_DwellG4WithLaserOn_FiresBurnMark()
    {
        int port = 23509;
        TcpServer.Instance.Start(port);
        var burned = new List<(float x, float y, float p)>();
        void OnBurn(float x, float y, float p) => burned.Add((x, y, p));
        EmulatorLogic.Instance.BurnMark += OnBurn;
        try
        {
            SerialInterface.Instance.Connect($"TCP:127.0.0.1:{port}", 115200);
            try
            {
                SerialInterface.Instance.Write("G0 X42 Y73\n");
                SerialInterface.Instance.Write("M3 S500\n");
                SerialInterface.Instance.Write("G4 P0.1\n");
                SerialInterface.Instance.Write("M5\n");
                await Task.Delay(500);

                Assert.Contains(burned, b => Math.Abs(b.x - 42f) < 1f && Math.Abs(b.y - 73f) < 1f && b.p >= 500f);
            }
            finally
            {
                SerialInterface.Instance.Disconnect();
            }
        }
        finally
        {
            EmulatorLogic.Instance.BurnMark -= OnBurn;
        }
    }

    [Fact]
    public void Orientation_AsymmetricBedFeatures_AreRightSideUpAcrossAllViews()
    {
        var cam = VirtualCamera.Instance;
        float origOx = cam.OffsetX, origOy = cam.OffsetY, origOz = cam.OffsetZ;
        float origFovW = cam.FovWidth, origFovH = cam.FovHeight;
        int origRx = cam.ResX, origRy = cam.ResY;
        bool origDist = cam.SimulateDistortion;
        float origK1 = cam.DistortionK1, origK2 = cam.DistortionK2;
        bool origCross = cam.DrawCrosshair;
        float origNoise = cam.NoiseLevel;
        float origX = EmulatorLogic.Instance.X, origY = EmulatorLogic.Instance.Y;

        try
        {
            const float fovW = 200f, fovH = 150f;
            cam.OffsetX = 50f;
            cam.OffsetY = 0f;
            cam.OffsetZ = 100f;
            cam.FovWidth = fovW;
            cam.FovHeight = fovH;
            cam.ResX = 1280;
            cam.ResY = 960;
            cam.SimulateDistortion = false;
            cam.DistortionK1 = 0f;
            cam.DistortionK2 = 0f;
            cam.DrawCrosshair = false;
            cam.NoiseLevel = 0f;

            // Bed with ChArUco board at (50, 50) -> [50..170] x [50..170],
            // RED square at top-left (35, 165), BLUE square at bottom-right (185, 55).
            using var bed = new Bitmap((int)(WorkAreaW * BedScale), (int)(WorkAreaH * BedScale));
            using (var g = Graphics.FromImage(bed)) g.Clear(Color.Beige);

            EmulatorBoardRenderer.DrawBoard(bed, BedScale, 50f, 50f, 5, 120f,
                new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_50));
            DrawRedTarget(bed, 35f, 165f, 14f);
            var blueTl = EmulatorBoardRenderer.CncToBedPixel(
                new PointF(185f - 7f, 55f + 7f), BedScale, bed.Height);
            using (var g = Graphics.FromImage(bed))
            using (var blueBrush = new SolidBrush(Color.FromArgb(255, 0, 60, 230)))
                g.FillRectangle(blueBrush, blueTl.X, blueTl.Y, 14f * BedScale, 14f * BedScale);

            var engine = new CameraCalibrationEngine(AppBoardConfig());

            // 1. Direct bed bitmap detects the unmirrored ChArUco board.
            using (var bedMat = CameraCalibrationEngine.BitmapToMat(bed))
            using (var bedDet = engine.DetectBoard(bedMat))
            {
                Assert.True(bedDet.Detected, "ChArUco board must be unmirrored and detectable on bed bitmap");
            }

            // Capture frame centered on (110, 110) -> covers X:[10..210], Y:[35..185].
            EmulatorLogic.Instance.X = 60f;
            EmulatorLogic.Instance.Y = 110f;
            using var raw = cam.Capture(bed, BedScale);
            using var rawMat = CameraCalibrationEngine.BitmapToMat(raw);

            // 2. Raw VirtualCamera feed (shown in LensCalibrationForm, OffsetCalibrationForm, CameraRegistrationForm):
            // RED (35, 165) must appear in the top-left quadrant; BLUE (185, 55) in the bottom-right quadrant.
            bool IsRed(Color c) => c.R > 170 && c.G < 80 && c.B < 80;
            bool IsBlue(Color c) => c.B > 170 && c.R < 80;
            PointF? FindBitmapColorCentroid(Bitmap bmp, Func<Color, bool> pred, int minAlpha = 0)
            {
                double sx = 0, sy = 0;
                int cnt = 0;
                for (int y = 0; y < bmp.Height; y++)
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        Color c = bmp.GetPixel(x, y);
                        if (c.A >= minAlpha && pred(c))
                        {
                            sx += x; sy += y; cnt++;
                        }
                    }
                return cnt > 0 ? new PointF((float)(sx / cnt), (float)(sy / cnt)) : null;
            }

            var rawRed = FindBitmapColorCentroid(raw, IsRed);
            var rawBlue = FindBitmapColorCentroid(raw, IsBlue);
            Assert.NotNull(rawRed);
            Assert.NotNull(rawBlue);
            Assert.True(rawRed!.Value.X < raw.Width / 2f && rawRed.Value.Y < raw.Height / 2f,
                $"Raw feed RED should be top-left, got {rawRed}");
            Assert.True(rawBlue!.Value.X > raw.Width / 2f && rawBlue.Value.Y > raw.Height / 2f,
                $"Raw feed BLUE should be bottom-right, got {rawBlue}");

            // 3. ScanMosaicBuilder (row 0 = top +Y): RED above & left of BLUE at world (35,165) and (185,55).
            var bounds = new RectangleF(0f, 0f, WorkAreaW, WorkAreaH);
            var mosaic = new ScanMosaicBuilder(bounds, pixelsPerMm: 2f);
            using (var scanFrame = CameraCalibrationEngine.CreateScanFrame(raw, null, featherFraction: 0f))
            {
                mosaic.AddFrame(scanFrame, 110f, 110f, fovW, fovH);
            }
            using var composite = mosaic.RenderBitmap();
            var mosRed = FindBitmapColorCentroid(composite, IsRed, 128);
            var mosBlue = FindBitmapColorCentroid(composite, IsBlue, 128);
            Assert.NotNull(mosRed);
            Assert.NotNull(mosBlue);
            Assert.True(mosRed!.Value.Y < mosBlue!.Value.Y && mosRed.Value.X < mosBlue.Value.X,
                $"Mosaic RED should be top-left of BLUE: red={mosRed}, blue={mosBlue}");
            float mosRedWx = bounds.X + (mosRed.Value.X + 0.5f) / composite.Width * bounds.Width;
            float mosRedWy = bounds.Bottom - (mosRed.Value.Y + 0.5f) / composite.Height * bounds.Height;
            Assert.InRange(mosRedWx, 32f, 38f);
            Assert.InRange(mosRedWy, 162f, 168f);

            // 4. CameraOverlayMapper.TryCreateRectifiedOverlay: RED above & left of BLUE.
            double fx = 1280.0 * 100.0 / fovW;
            double fy = 960.0 * 100.0 / fovH;
            var intr = new CameraIntrinsics
            {
                CameraMatrix = new[] { fx, 0, 640.0, 0, fy, 480.0, 0, 0, 1.0 },
                DistCoeffs = new double[5],
                CalibratedImageWidth = 1280,
                CalibratedImageHeight = 960
            };
            var homography = engine.ComputeWorkAreaHomography(rawMat, intr, 50f, 50f, 0f);
            Assert.NotNull(homography);
            Assert.True(CameraOverlayMapper.TryCreateRectifiedOverlay(
                raw, homography!, out var rectified, out _, out _, intr));
            using (rectified)
            {
                var recRed = FindBitmapColorCentroid(rectified, IsRed);
                var recBlue = FindBitmapColorCentroid(rectified, IsBlue);
                Assert.NotNull(recRed);
                Assert.NotNull(recBlue);
                Assert.True(recRed!.Value.Y < recBlue!.Value.Y && recRed.Value.X < recBlue.Value.X,
                    $"Rectified overlay RED should be top-left of BLUE: red={recRed}, blue={recBlue}");
            }

            // 5. Simulated WorkbenchControl Y-up canvas using DrawCameraBackground destPoints:
            // RED (top +Y) renders ABOVE (smaller screen Y) and LEFT of BLUE on screen.
            using var canvas = new Bitmap(500, 400);
            using (var g = Graphics.FromImage(canvas))
            {
                g.Clear(Color.White);
                g.TranslateTransform(250f, 200f);
                g.ScaleTransform(2f, -2f);
                g.TranslateTransform(-110f, -110f);
                PointF[] destPoints =
                {
                    new PointF(bounds.X, bounds.Y + bounds.Height),
                    new PointF(bounds.X + bounds.Width, bounds.Y + bounds.Height),
                    new PointF(bounds.X, bounds.Y)
                };
                g.DrawImage(composite, destPoints,
                    new RectangleF(0, 0, composite.Width, composite.Height),
                    GraphicsUnit.Pixel);
            }
            var wbRed = FindBitmapColorCentroid(canvas, IsRed);
            var wbBlue = FindBitmapColorCentroid(canvas, IsBlue);
            Assert.NotNull(wbRed);
            Assert.NotNull(wbBlue);
            Assert.True(wbRed!.Value.Y < wbBlue!.Value.Y && wbRed.Value.X < wbBlue.Value.X,
                $"Workbench canvas RED should be top-left of BLUE: red={wbRed}, blue={wbBlue}");
        }
        finally
        {
            cam.OffsetX = origOx; cam.OffsetY = origOy; cam.OffsetZ = origOz;
            cam.FovWidth = origFovW; cam.FovHeight = origFovH;
            cam.ResX = origRx; cam.ResY = origRy;
            cam.SimulateDistortion = origDist;
            cam.DistortionK1 = origK1; cam.DistortionK2 = origK2;
            cam.DrawCrosshair = origCross;
            cam.NoiseLevel = origNoise;
            EmulatorLogic.Instance.X = origX;
            EmulatorLogic.Instance.Y = origY;
        }
    }
}
