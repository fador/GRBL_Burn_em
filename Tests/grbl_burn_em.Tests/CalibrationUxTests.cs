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
}
