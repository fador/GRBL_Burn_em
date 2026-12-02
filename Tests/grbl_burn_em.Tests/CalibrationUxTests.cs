/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Windows.Forms;
using Emgu.CV;
using Emgu.CV.Aruco;
using Emgu.CV.CvEnum;
using Emgu.CV.Structure;
using grbl_burn_em.Data;
using grbl_burn_em.Forms;
using grbl_burn_em_emulator;
using Xunit;

namespace grbl_burn_em.Tests;

[Collection("Emulator")]
public class CalibrationUxTests
{
    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (captured != null) throw new Exception("STA UI test failed", captured);
    }

    private static IEnumerable<Control> GetAllControls(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var child in GetAllControls(c))
                yield return child;
        }
    }

    private static void AssertGroupBoxesHaveNoClippedChildren(Form form)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(-32000, -32000);
        form.ShowInTaskbar = false;
        form.Opacity = 0;
        form.Show();
        Application.DoEvents();
        form.PerformLayout();
        Application.DoEvents();

        foreach (var gb in GetAllControls(form).OfType<GroupBox>())
        {
            Assert.True(gb.ClientSize.Width > 0 && gb.ClientSize.Height > 0,
                $"{form.Name}/{gb.Text}: GroupBox collapsed to {gb.ClientSize}");

            foreach (Control child in gb.Controls)
            {
                if (!child.Visible) continue;
                Assert.True(child.Bottom <= gb.ClientSize.Height + 2,
                    $"{form.GetType().Name} GroupBox '{gb.Text}': child '{child.Name}/{child.Text}' bottom {child.Bottom} > clientHeight {gb.ClientSize.Height}");
                Assert.True(child.Right <= gb.ClientSize.Width + 2,
                    $"{form.GetType().Name} GroupBox '{gb.Text}': child '{child.Name}/{child.Text}' right {child.Right} > clientWidth {gb.ClientSize.Width}");
            }
        }
    }

    [Fact]
    public void AllCalibrationDialogs_HaveNoClippedGroupBoxControls()
    {
        var store = CameraManager.Instance.CalibrationStore;
        var prevIntr = store.Intrinsics;
        var prevOffset = store.Offset;
        var prevBoard = store.BoardConfig;
        try
        {
            store.BoardConfig = new CharucoBoardConfig();
            store.Intrinsics = new CameraIntrinsics
            {
                CameraMatrix = new[] { 1280.0, 0, 640, 0, 1280.0, 480, 0, 0, 1 },
                DistCoeffs = new[] { -0.2, 0.0, 0, 0, 0 },
                ReprojectionError = 0.25,
                CalibratedImageWidth = 1280,
                CalibratedImageHeight = 960,
                CalibratedHeightMm = 100.0
            };
            store.Offset = new HeadMountedOffset { OffsetX = 50f, OffsetY = -15f, OffsetZ = 100f };

            RunOnStaThread(() =>
            {
                using (var f = new OffsetCalibrationForm()) AssertGroupBoxesHaveNoClippedChildren(f);
                using (var f = new LensCalibrationForm()) AssertGroupBoxesHaveNoClippedChildren(f);
                using (var f = new WorkspaceScanForm()) AssertGroupBoxesHaveNoClippedChildren(f);
                using (var f = new ManualCalibrationForm()) AssertGroupBoxesHaveNoClippedChildren(f);
                using (var f = new CharucoBoardSetupForm()) AssertGroupBoxesHaveNoClippedChildren(f);
                using (var f = new CameraRegistrationForm()) AssertGroupBoxesHaveNoClippedChildren(f);
            });
        }
        finally
        {
            store.Intrinsics = prevIntr;
            store.Offset = prevOffset;
            store.BoardConfig = prevBoard;
        }
    }

    [Fact]
    public void OffsetCalibrationForm_DirectInputAndCalibZ_UpdatesOffsetAndFov()
    {
        var store = CameraManager.Instance.CalibrationStore;
        var prevIntr = store.Intrinsics;
        var prevOffset = store.Offset;
        try
        {
            store.Intrinsics = new CameraIntrinsics
            {
                CameraMatrix = new[] { 1280.0, 0, 640, 0, 1280.0, 480, 0, 0, 1 },
                DistCoeffs = new double[5],
                ReprojectionError = 0.2,
                CalibratedImageWidth = 1280,
                CalibratedImageHeight = 960,
                CalibratedHeightMm = 100.0
            };
            // Saved offset has OffsetZ == 0 (e.g. from older manual calibration); form should pre-fill Z from CalibratedHeightMm.
            store.Offset = new HeadMountedOffset { OffsetX = 48.5f, OffsetY = -12.0f, OffsetZ = 0f };

            RunOnStaThread(() =>
            {
                using var form = new OffsetCalibrationForm();
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-32000, -32000);
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Show();
                Application.DoEvents();

                Assert.Equal(48.5f, form.OffsetXValue, 2);
                Assert.Equal(-12.0f, form.OffsetYValue, 2);
                Assert.Equal(100.0f, form.OffsetZValue, 1);
                Assert.Contains("100.0 × 75.0", form.FovText);
                Assert.True(form.CanSave);

                form.OffsetXValue = 55.25f;
                form.OffsetYValue = -18.75f;
                form.OffsetZValue = 120.0f;
                Assert.Equal(55.25f, form.OffsetXValue, 2);
                Assert.Equal(-18.75f, form.OffsetYValue, 2);
                Assert.Equal(120.0f, form.OffsetZValue, 1);
                Assert.Contains("120.0 × 90.0", form.FovText);
                Assert.False(form.IsManualMeasuring);
            });
        }
        finally
        {
            store.Intrinsics = prevIntr;
            store.Offset = prevOffset;
        }
    }

    [Fact]
    public void OffsetCalibrationForm_ComputeManualOffset_FollowsCameraEqualsHeadPlusOffset()
    {
        // Laser burned mark at head=(100, 100). User jogs head to (50, 115) so camera
        // sits over (100, 100): Offset = (100, 100) - (50, 115) = (+50, -15).
        var off = OffsetCalibrationForm.ComputeManualOffset(new PointF(100f, 100f), new PointF(50f, 115f));
        Assert.Equal(50f, off.X, 3);
        Assert.Equal(-15f, off.Y, 3);
    }

    [Fact]
    public void OffsetCalibrationForm_DrawPreviewCrosshair_DrawsVisibleReticleAtCenter()
    {
        using var bmp = new Bitmap(200, 160, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
            g.Clear(Color.White);

        OffsetCalibrationForm.DrawPreviewCrosshair(bmp, 100f, 80f);

        // Along the horizontal arm near center, pixels must be drawn (no longer pure white).
        Color armPx = bmp.GetPixel(112, 80);
        Assert.True(armPx.R < 250 || armPx.G < 250 || armPx.B < 250,
            $"expected reticle pixel at (112,80), got {armPx}");
        // Far corner stays untouched.
        Color cornerPx = bmp.GetPixel(5, 5);
        Assert.Equal(255, cornerPx.R);
        Assert.Equal(255, cornerPx.G);
        Assert.Equal(255, cornerPx.B);
    }

    [Theory]
    [InlineData(140f, 105f, -0.25f)]
    [InlineData(120f, 90f, 0.25f)]
    public void CoplanarLensCalibration_PopulatesCalibratedHeightMm_MatchingTrueFov(
        float trueFovW, float trueFovH, float k1)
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
            cam.OffsetX = 50f; cam.OffsetY = 0f; cam.OffsetZ = 100f;
            cam.FovWidth = trueFovW; cam.FovHeight = trueFovH;
            cam.ResX = 1280; cam.ResY = 960;
            cam.SimulateDistortion = true;
            cam.DistortionK1 = k1;
            cam.DistortionK2 = 0f;
            cam.DrawCrosshair = false;
            cam.NoiseLevel = 0f;

            using var bed = new Bitmap(600, 600);
            using (var g = Graphics.FromImage(bed)) g.Clear(Color.Beige);
            EmulatorBoardRenderer.DrawBoard(bed, 1.5f, 50f, 50f, 5, 120f,
                new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_50));

            var cfg = new CharucoBoardConfig
            {
                DictionaryName = "DICT_4X4_50",
                SquaresX = 5,
                SquaresY = 5,
                SquareLengthMm = 24f,
                MarkerLengthMm = 16.8f
            };
            var engine = new CameraCalibrationEngine(cfg);

            var mats = new List<Mat>();
            CameraIntrinsics? intrinsics;
            try
            {
                for (int r = 0; r < 5; r++)
                {
                    for (int c = 0; c < 5; c++)
                    {
                        EmulatorLogic.Instance.X = 60f + (c - 2) * 25f;
                        EmulatorLogic.Instance.Y = 110f + (r - 2) * 25f;
                        using var raw = cam.Capture(bed, 1.5f);
                        mats.Add(CameraCalibrationEngine.BitmapToMat(raw));
                    }
                }
                intrinsics = engine.CalibrateLens(mats);
            }
            finally
            {
                foreach (var m in mats) m.Dispose();
            }

            Assert.NotNull(intrinsics);
            Assert.True(intrinsics!.CalibratedHeightMm > 0, "CalibratedHeightMm should be populated");

            var (fovW, fovH, _, _) = CameraCalibrationEngine.ComputeScanGeometry(
                intrinsics, (float)intrinsics.CalibratedHeightMm, 1280, 960);

            Assert.True(Math.Abs(fovW - trueFovW) < 1.5f,
                $"expected fovW={trueFovW}, got {fovW:F2} (CalibratedHeightMm={intrinsics.CalibratedHeightMm:F2})");
            Assert.True(Math.Abs(fovH - trueFovH) < 1.5f,
                $"expected fovH={trueFovH}, got {fovH:F2}");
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

    [Theory]
    [InlineData(false, 0f)]
    [InlineData(true, -0.2f)]
    [InlineData(true, 0.2f)]
    public void QuickCalibSingleView_EmulatorWithDistortion_PopulatesCalibratedHeightAndStitchesCleanMosaic(
        bool simulateDistortion, float k1)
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
            const float trueFovW = 140f, trueFovH = 105f;
            const float offX = 50f, offY = 0f;
            const float bedScale = 1.5f;
            const float workW = 400f, workH = 400f;

            cam.OffsetX = offX;
            cam.OffsetY = offY;
            cam.OffsetZ = 100f;
            cam.FovWidth = trueFovW;
            cam.FovHeight = trueFovH;
            cam.ResX = 1280;
            cam.ResY = 960;
            cam.SimulateDistortion = simulateDistortion;
            cam.DistortionK1 = k1;
            cam.DistortionK2 = 0f;
            cam.DrawCrosshair = false;
            cam.NoiseLevel = 0f;

            using var bed = new Bitmap((int)(workW * bedScale), (int)(workH * bedScale));
            using (var g = Graphics.FromImage(bed))
            {
                g.Clear(Color.Beige);
                using var blueBrush = new SolidBrush(Color.FromArgb(255, 0, 70, 220));
                var hTl = EmulatorBoardRenderer.CncToBedPixel(new PointF(20f, 261.5f), bedScale, bed.Height);
                g.FillRectangle(blueBrush, hTl.X, hTl.Y, 360f * bedScale, 3f * bedScale);

                using var redBrush = new SolidBrush(Color.FromArgb(255, 220, 0, 0));
                foreach (var (tx, ty) in new[] { (260f, 220f), (90f, 310f) })
                {
                    var tl = EmulatorBoardRenderer.CncToBedPixel(new PointF(tx - 7f, ty + 7f), bedScale, bed.Height);
                    g.FillRectangle(redBrush, tl.X, tl.Y, 14f * bedScale, 14f * bedScale);
                }
            }

            EmulatorBoardRenderer.DrawBoard(bed, bedScale, 50f, 50f, 5, 120f,
                new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_50));

            var cfg = new CharucoBoardConfig
            {
                DictionaryName = "DICT_4X4_50",
                SquaresX = 5,
                SquaresY = 5,
                SquareLengthMm = 24f,
                MarkerLengthMm = 16.8f
            };
            var engine = new CameraCalibrationEngine(cfg);

            // Capture a single central view over the board (board center is (110, 110); head at (60, 110)).
            EmulatorLogic.Instance.X = 60f;
            EmulatorLogic.Instance.Y = 110f;
            CameraIntrinsics? intrinsics;
            using (var singleRaw = cam.Capture(bed, bedScale))
            using (var singleMat = CameraCalibrationEngine.BitmapToMat(singleRaw))
            {
                intrinsics = engine.CalibrateSingleView(singleMat);
            }

            Assert.NotNull(intrinsics);
            Assert.True(intrinsics!.IsValid);
            Assert.True(intrinsics.CalibratedHeightMm > 0, "CalibratedHeightMm must be populated by CalibrateSingleView");
            Assert.True(intrinsics.IsCoplanarCalibration);
            Assert.True(CameraCalibrationEngine.IsDistortionMonotonic(
                1280, 960, intrinsics.CameraMatrix[0], intrinsics.CameraMatrix[4],
                intrinsics.CameraMatrix[2], intrinsics.CameraMatrix[5],
                intrinsics.DistCoeffs[0], intrinsics.DistCoeffs[1]));

            float effectiveZ = (float)intrinsics.CalibratedHeightMm;
            var (fovW, fovH, shiftX, shiftY) = CameraCalibrationEngine.ComputeScanGeometry(
                intrinsics, effectiveZ, 1280, 960);

            Assert.True(Math.Abs(fovW - trueFovW) < 4.0f,
                $"k1={k1}: expected fovW ~ {trueFovW}, got {fovW:F2} (CalibratedHeightMm={effectiveZ:F2})");
            Assert.True(Math.Abs(fovH - trueFovH) < 4.0f,
                $"k1={k1}: expected fovH ~ {trueFovH}, got {fovH:F2}");

            // Simulate scan with OffsetZ = 0 (relying on CalibratedHeightMm) and verify mosaic targets.
            var (fracX, fracY) = CameraCalibrationEngine.ComputeValidFovScale(1280, 960, intrinsics);
            var gridPoints = WorkspaceScanForm.ComputeScanGridPoints(
                workW, workH, fovW * fracX, fovH * fracY, offX, offY, overlap: 0.2f);

            var bounds = new RectangleF(0f, 0f, workW, workH);
            var mosaic = new ScanMosaicBuilder(bounds, pixelsPerMm: 2f);
            foreach (var pt in gridPoints)
            {
                EmulatorLogic.Instance.X = pt.X;
                EmulatorLogic.Instance.Y = pt.Y;
                using var raw = cam.Capture(bed, bedScale);
                using var rawMat = CameraCalibrationEngine.BitmapToMat(raw);
                var scaled = CameraCalibrationEngine.ScaleIntrinsics(intrinsics, raw.Width, raw.Height);
                using var undMat = engine.UndistortImage(rawMat, scaled);
                using var undBmp = CameraCalibrationEngine.MatToBitmap(undMat);
                using var scanFrame = CameraCalibrationEngine.CreateScanFrame(undBmp, scaled);

                mosaic.AddFrame(scanFrame, pt.X + offX + shiftX, pt.Y + offY + shiftY, fovW, fovH);
            }

            using var composite = mosaic.RenderBitmap();
            foreach (var (tx, ty) in new[] { (260f, 220f), (90f, 310f) })
            {
                int x0 = Math.Max(0, (int)Math.Floor((tx - 15f) / workW * composite.Width));
                int x1 = Math.Min(composite.Width - 1, (int)Math.Ceiling((tx + 15f) / workW * composite.Width));
                int y0 = Math.Max(0, (int)Math.Floor((workH - (ty + 15f)) / workH * composite.Height));
                int y1 = Math.Min(composite.Height - 1, (int)Math.Ceiling((workH - (ty - 15f)) / workH * composite.Height));
                double sx = 0, sy = 0;
                int cnt = 0;
                for (int my = y0; my <= y1; my++)
                {
                    float wy = workH - (my + 0.5f) / composite.Height * workH;
                    for (int mx = x0; mx <= x1; mx++)
                    {
                        Color c = composite.GetPixel(mx, my);
                        if (c.A > 128 && c.R > 170 && c.G < 80 && c.B < 80)
                        {
                            float wx = (mx + 0.5f) / composite.Width * workW;
                            sx += wx; sy += wy; cnt++;
                        }
                    }
                }
                Assert.True(cnt > 0, $"Target ({tx},{ty}) not found in Quick Calib mosaic");
                float cx = (float)(sx / cnt), cy = (float)(sy / cnt);
                Assert.True(Math.Abs(cx - tx) < 2.5f && Math.Abs(cy - ty) < 2.5f,
                    $"k1={k1} target ({tx},{ty}): got ({cx:F2},{cy:F2})");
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
    public void CalibrateLens3D_TiltedViews_PopulatesCalibratedHeightMm()
    {
        var cfg = new CharucoBoardConfig
        {
            DictionaryName = "DICT_4X4_50",
            SquaresX = 5,
            SquaresY = 5,
            SquareLengthMm = 24f,
            MarkerLengthMm = 16.8f
        };

        const int imgW = 1280, imgH = 960;
        var trueIntr = new CameraIntrinsics
        {
            CameraMatrix = new[] { 900.0, 0.0, imgW / 2.0, 0.0, 900.0, imgH / 2.0, 0.0, 0.0, 1.0 },
            DistCoeffs = new double[5],
            CalibratedImageWidth = imgW,
            CalibratedImageHeight = imgH
        };

        const int pxPerSq = 120;
        const int margin = 80;
        int bW = cfg.SquaresX * pxPerSq + 2 * margin;
        int bH = cfg.SquaresY * pxPerSq + 2 * margin;
        using var board = cfg.CreateBoard();
        using var boardImg = new Mat(bH, bW, DepthType.Cv8U, 1);
        boardImg.SetTo(new MCvScalar(255));
        ArucoInvoke.GenerateImage(board, new Size(bW, bH), boardImg, margin, 1);

        float L = cfg.SquareLengthMm;
        var srcPts = new[]
        {
            new PointF(margin, margin),
            new PointF(margin + cfg.SquaresX * pxPerSq, margin),
            new PointF(margin + cfg.SquaresX * pxPerSq, margin + cfg.SquaresY * pxPerSq),
            new PointF(margin, margin + cfg.SquaresY * pxPerSq)
        };

        var poses = new (double rx, double ry, double rz, double tx, double ty, double tz)[]
        {
            (0.25, -0.15, 0.05, -55, -55, 280),
            (-0.25, 0.18, -0.08, -60, -50, 290),
            (0.18, 0.25, 0.20, -45, -60, 260),
            (-0.15, -0.25, -0.22, -65, -45, 310),
            (0.30, 0.05, 0.35, -50, -55, 270),
            (-0.30, -0.08, -0.30, -55, -50, 300),
            (0.05, 0.28, -0.15, -60, -60, 250),
            (0.12, -0.28, 0.25, -48, -48, 320),
        };

        var frames = new List<Mat>();
        try
        {
            foreach (var p in poses)
            {
                double[] rvec = { p.rx, p.ry, p.rz };
                double[] tvec = { p.tx, p.ty, p.tz };
                var dstPts = new[]
                {
                    CameraCalibrationEngine.ProjectBoardPoint(0, 0, rvec, tvec, trueIntr),
                    CameraCalibrationEngine.ProjectBoardPoint(cfg.SquaresX * L, 0, rvec, tvec, trueIntr),
                    CameraCalibrationEngine.ProjectBoardPoint(cfg.SquaresX * L, cfg.SquaresY * L, rvec, tvec, trueIntr),
                    CameraCalibrationEngine.ProjectBoardPoint(0, cfg.SquaresY * L, rvec, tvec, trueIntr)
                };

                using var hMat = CvInvoke.GetPerspectiveTransform(srcPts, dstPts);
                var warped = new Mat(imgH, imgW, DepthType.Cv8U, 1);
                warped.SetTo(new MCvScalar(220));
                CvInvoke.WarpPerspective(boardImg, warped, hMat, new Size(imgW, imgH),
                    Inter.Linear, Warp.Default, BorderType.Constant, new MCvScalar(220));
                frames.Add(warped);
            }

            var engine = new CameraCalibrationEngine(cfg);
            var result = engine.CalibrateLens(frames);

            Assert.NotNull(result);
            Assert.True(result!.IsValid);
            Assert.False(result.IsCoplanarCalibration);
            Assert.True(result.CalibratedHeightMm > 150 && result.CalibratedHeightMm < 450,
                $"Expected median 3D height near 285 mm, got {result.CalibratedHeightMm:F2}");
        }
        finally
        {
            foreach (var f in frames) f.Dispose();
        }
    }

    [Fact]
    public void OffsetCalibrationForm_CoplanarZWarning_ShownWhenZDiffersFromCalibZ()
    {
        var store = CameraManager.Instance.CalibrationStore;
        var prevIntr = store.Intrinsics;
        var prevOffset = store.Offset;
        try
        {
            store.Intrinsics = new CameraIntrinsics
            {
                CameraMatrix = new[] { 1280.0, 0, 640, 0, 1280.0, 480, 0, 0, 1 },
                DistCoeffs = new double[5],
                ReprojectionError = 0.2,
                CalibratedImageWidth = 1280,
                CalibratedImageHeight = 960,
                CalibratedHeightMm = 140.0,
                IsCoplanarCalibration = true
            };
            store.Offset = new HeadMountedOffset { OffsetX = 50f, OffsetY = 0f, OffsetZ = 140f };

            RunOnStaThread(() =>
            {
                using var form = new OffsetCalibrationForm();
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-32000, -32000);
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Show();
                Application.DoEvents();

                Assert.DoesNotContain("Use Calib Z", form.FovText);

                form.OffsetZValue = 100.0f;
                Assert.Contains("100.0", form.FovText);
                Assert.Contains("Use Calib Z", form.FovText);
            });
        }
        finally
        {
            store.Intrinsics = prevIntr;
            store.Offset = prevOffset;
        }
    }

    [Fact]
    public void CharucoBoardSetupForm_EmulatorPreset_SetsMatchingDimensions()
    {
        RunOnStaThread(() =>
        {
            using var form = new CharucoBoardSetupForm();
            form.ApplyEmulatorPreset();
            Assert.Contains("100.0 × 100.0 mm", form.BoardSummaryText);
            Assert.Contains("20.0 mm", form.BoardSummaryText);
            Assert.Contains("14.0 mm", form.BoardSummaryText);
        });
    }

    [Theory]
    [InlineData(false, 0f)]
    [InlineData(true, 0.15f)]
    public void AutoCaptureCalibration_WithWrongBoardSquareLength_RecoversExactFovAndCleanMosaicFromMachineMotion(
        bool simulateDistortion, float k1)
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
            const float trueFovW = 140f, trueFovH = 105f;
            const float offX = 50f, offY = 0f;
            const float bedScale = 1.5f;
            const float workW = 400f, workH = 400f;

            cam.OffsetX = offX;
            cam.OffsetY = offY;
            cam.OffsetZ = 100f;
            cam.FovWidth = trueFovW;
            cam.FovHeight = trueFovH;
            cam.ResX = 1280;
            cam.ResY = 960;
            cam.SimulateDistortion = simulateDistortion;
            cam.DistortionK1 = k1;
            cam.DistortionK2 = 0f;
            cam.DrawCrosshair = false;
            cam.NoiseLevel = 0f;

            using var bed = new Bitmap((int)(workW * bedScale), (int)(workH * bedScale));
            using (var g = Graphics.FromImage(bed))
            {
                g.Clear(Color.Beige);
                using var redBrush = new SolidBrush(Color.FromArgb(255, 220, 0, 0));
                foreach (var (tx, ty) in new[] { (260f, 220f), (90f, 310f) })
                {
                    var tl = EmulatorBoardRenderer.CncToBedPixel(new PointF(tx - 7f, ty + 7f), bedScale, bed.Height);
                    g.FillRectangle(redBrush, tl.X, tl.Y, 14f * bedScale, 14f * bedScale);
                }
            }

            // Bed has a 120 mm (24 mm square) 5x5 board, while app BoardConfig is misconfigured to 20 mm squares.
            EmulatorBoardRenderer.DrawBoard(bed, bedScale, 50f, 50f, 5, 120f,
                new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_50));

            var wrongCfg = new CharucoBoardConfig
            {
                DictionaryName = "DICT_4X4_50",
                SquaresX = 5,
                SquaresY = 5,
                SquareLengthMm = 20f,
                MarkerLengthMm = 15f
            };
            var engine = new CameraCalibrationEngine(wrongCfg);

            var mats = new List<Mat>();
            var positions = new List<PointF?>();
            CameraIntrinsics? intrinsics;
            try
            {
                for (int r = 0; r < 5; r++)
                {
                    for (int c = 0; c < 5; c++)
                    {
                        float hx = 60f + (c - 2) * 25f;
                        float hy = 110f + (r - 2) * 25f;
                        EmulatorLogic.Instance.X = hx;
                        EmulatorLogic.Instance.Y = hy;
                        using var raw = cam.Capture(bed, bedScale);
                        mats.Add(CameraCalibrationEngine.BitmapToMat(raw));
                        positions.Add(new PointF(hx, hy));
                    }
                }
                intrinsics = engine.CalibrateLens(mats, positions);
            }
            finally
            {
                foreach (var m in mats) m.Dispose();
            }

            Assert.NotNull(intrinsics);
            Assert.True(intrinsics!.IsValid);
            Assert.InRange(intrinsics.MeasuredSquareLengthMm, 23.4, 24.6);

            var (fovW, fovH, shiftX, shiftY) = CameraCalibrationEngine.ComputeScanGeometry(
                intrinsics, (float)intrinsics.CalibratedHeightMm, 1280, 960);

            Assert.True(Math.Abs(fovW - trueFovW) < 2.0f,
                $"k1={k1}: expected fovW ~ {trueFovW}, got {fovW:F2}");
            Assert.True(Math.Abs(fovH - trueFovH) < 2.0f,
                $"k1={k1}: expected fovH ~ {trueFovH}, got {fovH:F2}");

            var (fracX, fracY) = CameraCalibrationEngine.ComputeValidFovScale(1280, 960, intrinsics);
            var gridPoints = WorkspaceScanForm.ComputeScanGridPoints(
                workW, workH, fovW * fracX, fovH * fracY, offX, offY, overlap: 0.2f);

            var bounds = new RectangleF(0f, 0f, workW, workH);
            var mosaic = new ScanMosaicBuilder(bounds, pixelsPerMm: 2f);
            foreach (var pt in gridPoints)
            {
                EmulatorLogic.Instance.X = pt.X;
                EmulatorLogic.Instance.Y = pt.Y;
                using var raw = cam.Capture(bed, bedScale);
                using var rawMat = CameraCalibrationEngine.BitmapToMat(raw);
                var scaled = CameraCalibrationEngine.ScaleIntrinsics(intrinsics, raw.Width, raw.Height);
                using var undMat = engine.UndistortImage(rawMat, scaled);
                using var undBmp = CameraCalibrationEngine.MatToBitmap(undMat);
                using var scanFrame = CameraCalibrationEngine.CreateScanFrame(undBmp, scaled);

                mosaic.AddFrame(scanFrame, pt.X + offX + shiftX, pt.Y + offY + shiftY, fovW, fovH);
            }

            using var composite = mosaic.RenderBitmap();
            foreach (var (tx, ty) in new[] { (260f, 220f), (90f, 310f) })
            {
                int x0 = Math.Max(0, (int)Math.Floor((tx - 15f) / workW * composite.Width));
                int x1 = Math.Min(composite.Width - 1, (int)Math.Ceiling((tx + 15f) / workW * composite.Width));
                int y0 = Math.Max(0, (int)Math.Floor((workH - (ty + 15f)) / workH * composite.Height));
                int y1 = Math.Min(composite.Height - 1, (int)Math.Ceiling((workH - (ty - 15f)) / workH * composite.Height));
                double sx = 0, sy = 0;
                int cnt = 0;
                for (int my = y0; my <= y1; my++)
                {
                    float wy = workH - (my + 0.5f) / composite.Height * workH;
                    for (int mx = x0; mx <= x1; mx++)
                    {
                        Color c = composite.GetPixel(mx, my);
                        if (c.A > 128 && c.R > 170 && c.G < 80 && c.B < 80)
                        {
                            float wx = (mx + 0.5f) / composite.Width * workW;
                            sx += wx; sy += wy; cnt++;
                        }
                    }
                }
                Assert.True(cnt > 0, $"Target ({tx},{ty}) not found in mosaic");
                float cx = (float)(sx / cnt), cy = (float)(sy / cnt);
                Assert.True(Math.Abs(cx - tx) < 2.0f && Math.Abs(cy - ty) < 2.0f,
                    $"k1={k1} target ({tx},{ty}): got ({cx:F2},{cy:F2})");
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
    public void AutoCaptureCalibration_StationaryPositions_FallsBackToBoardScale()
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
            cam.OffsetX = 50f; cam.OffsetY = 0f; cam.OffsetZ = 100f;
            cam.FovWidth = 140f; cam.FovHeight = 105f;
            cam.ResX = 1280; cam.ResY = 960;
            cam.SimulateDistortion = false;
            cam.DistortionK1 = 0f; cam.DistortionK2 = 0f;
            cam.DrawCrosshair = false;
            cam.NoiseLevel = 0f;

            using var bed = new Bitmap(600, 600);
            using (var g = Graphics.FromImage(bed)) g.Clear(Color.Beige);
            EmulatorBoardRenderer.DrawBoard(bed, 1.5f, 50f, 50f, 5, 120f,
                new Dictionary(Dictionary.PredefinedDictionaryName.Dict4X4_50));

            var cfg = new CharucoBoardConfig
            {
                DictionaryName = "DICT_4X4_50",
                SquaresX = 5,
                SquaresY = 5,
                SquareLengthMm = 24f,
                MarkerLengthMm = 16.8f
            };
            var engine = new CameraCalibrationEngine(cfg);

            var mats = new List<Mat>();
            var stationaryPositions = new List<PointF?>();
            CameraIntrinsics? intrinsics;
            try
            {
                for (int r = 0; r < 3; r++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        EmulatorLogic.Instance.X = 60f + (c - 1) * 20f;
                        EmulatorLogic.Instance.Y = 110f + (r - 1) * 20f;
                        using var raw = cam.Capture(bed, 1.5f);
                        mats.Add(CameraCalibrationEngine.BitmapToMat(raw));
                        stationaryPositions.Add(new PointF(0f, 0f));
                    }
                }
                intrinsics = engine.CalibrateLens(mats, stationaryPositions);
            }
            finally
            {
                foreach (var m in mats) m.Dispose();
            }

            Assert.NotNull(intrinsics);
            Assert.True(intrinsics!.IsValid);
            Assert.Equal(0.0, intrinsics.MeasuredSquareLengthMm, 4);

            var (fovW, fovH, _, _) = CameraCalibrationEngine.ComputeScanGeometry(
                intrinsics, (float)intrinsics.CalibratedHeightMm, 1280, 960);
            Assert.InRange(fovW, 138f, 142f);
            Assert.InRange(fovH, 103f, 107f);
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
