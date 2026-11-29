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
                    pose!.Value.rvec, pose.Value.tvec, 50f, 50f, 0f, machineX: 70f, machineY: 130f);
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
                        new PointF(x, y),
                        new PointF(x + fovW, y),
                        new PointF(x, y + fovH)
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
    public void ComputeScanGeometry_ShiftY_MatchesFlippedCameraConvention()
    {
        // Principal point below center (cy = 500 > 480) -> optical center is in the +Y half
        // of the flipped image -> frame center shifts toward -Y (negative shiftY).
        var intrinsics = new CameraIntrinsics
        {
            CameraMatrix = new[] { 800.0, 0, 700, 0, 800.0, 500, 0, 0, 1 },
            DistCoeffs = new double[5],
            CalibratedImageWidth = 1280,
            CalibratedImageHeight = 960
        };

        var geom = CameraCalibrationEngine.ComputeScanGeometry(intrinsics, 100f, 1280, 960);
        Assert.Equal(-7.5f, geom.shiftX, 2);
        Assert.Equal(-2.5f, geom.shiftY, 2);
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
}
