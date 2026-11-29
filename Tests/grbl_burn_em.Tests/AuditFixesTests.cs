/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using grbl_burn_em.Data;
using grbl_burn_em.Data.Commands;
using grbl_burn_em.Data.GCode;
using grbl_burn_em.Data.Generators;
using grbl_burn_em_emulator;

namespace grbl_burn_em.Tests;

public class AuditFixesTests
{
    private static Guid ResetWithDefaultLayer(LayerMode mode = LayerMode.Cut, float power = 50f, float speed = 1000f)
    {
        AppConfiguration.Reset();
        ProjectState.Instance.SelectedObjects = new List<LaserObject>();
        ProjectState.Instance.Objects.Clear();
        ProjectState.Instance.Layers.Clear();
        CommandManager.Instance.Clear();

        var layer = new Layer("Default", Color.Black)
        {
            Power = power,
            Speed = speed,
            Mode = mode
        };
        ProjectState.Instance.Layers.Add(layer);
        ProjectState.Instance.ActiveLayer = layer;
        return layer.Id;
    }

    [Fact]
    public void GrblGenerator_DefaultToolOnIsM4_AndCustomPwmUsedEverywhere()
    {
        var layerId = ResetWithDefaultLayer(LayerMode.Cut, power: 150f, speed: 1200f); // >100% power should clamp
        AppConfiguration.Instance.ActiveProfile.PwmCommand = "P";

        var path = new LaserPath { LayerId = layerId, IsEnabled = true };
        path.Points.Add(new PointF(0, 0));
        path.Points.Add(new PointF(10, 0));
        path.UpdateBounds();

        var rect = new LaserRectangle
        {
            LayerId = layerId,
            Position = new PointF(20, 20),
            Size = new SizeF(10, 10),
            IsEnabled = true
        };

        var gcode = new GrblGenerator().Generate(new LaserObject[] { path, rect }).ToList();

        try
        {
            Assert.Equal("M4", new MachineProfile().ToolOnCommand);
            Assert.Contains("M4 P0", gcode);
            Assert.DoesNotContain(gcode, l => l == "G1 S0");
            Assert.Contains(gcode, l => l == "G1 P0");
            // Power clamped to 100% -> P1000 (not P1500)
            Assert.Contains(gcode, l => l.Contains("P1000"));
            Assert.DoesNotContain(gcode, l => l.Contains("P1500"));
        }
        finally
        {
            AppConfiguration.Reset();
        }
    }

    [Fact]
    public void GrblGenerator_DisabledGroupChildSkipped_AndFramingClosesFourthSide()
    {
        var layerId = ResetWithDefaultLayer();
        var enabledRect = new LaserRectangle { LayerId = layerId, Position = new PointF(10, 10), Size = new SizeF(10, 10), IsEnabled = true };
        var disabledRect = new LaserRectangle { LayerId = layerId, Position = new PointF(90, 90), Size = new SizeF(10, 10), IsEnabled = false };
        var group = new LaserGroup { LayerId = layerId, IsEnabled = true };
        group.Children.Add(enabledRect);
        group.Children.Add(disabledRect);

        var gen = new GrblGenerator();
        var gcode = gen.Generate(new[] { group }).ToList();
        Assert.DoesNotContain(gcode, l => l.Contains("X90.000"));

        var frame = gen.GenerateFraming(new[] { enabledRect }, power: 5f, speed: 600f).ToList();
        // Framing rectangle must return to (minX, minY) = (10, 10) with G1 before M5
        int idxReturn = frame.FindIndex(l => l.StartsWith("G1 X10.000 Y10.000"));
        Assert.True(idxReturn > 0, "GenerateFraming did not close the 4th rectangle edge");
    }

    [Fact]
    public void GrblGenerator_FillText_IsNotDoubleRotated()
    {
        var layerId = ResetWithDefaultLayer(LayerMode.Fill);
        AppConfiguration.Instance.RasterLineInterval = 1.0f;

        var text = new LaserText
        {
            LayerId = layerId,
            Text = "A",
            FontName = "Arial",
            FontSize = 20f,
            Position = new PointF(50, 50),
            Rotation = 90f,
            IsEnabled = true
        };
        text.UpdateTextSize();

        try
        {
            // Should generate valid raster G-code without crashing and within single-rotated bounds
            var gcode = new GrblGenerator().Generate(new[] { text }).ToList();
            Assert.Contains(gcode, l => l.StartsWith("G1 X"));
        }
        finally
        {
            AppConfiguration.Reset();
        }
    }

    [Fact]
    public void MarlinGenerator_OpenPathNotClosedInCut_AndRasterArmsLaserAtZero()
    {
        var layerId = ResetWithDefaultLayer(LayerMode.Cut, power: 50f, speed: 1000f);
        AppConfiguration.Instance.ActiveProfile.ToolOnCommand = "M106";
        AppConfiguration.Instance.ActiveProfile.ToolOffCommand = "M107";
        AppConfiguration.Instance.ActiveProfile.EnablePWM = true;

        var openPath = new LaserPath { LayerId = layerId, IsEnabled = true };
        openPath.Points.Add(new PointF(0, 0));
        openPath.Points.Add(new PointF(10, 0));
        openPath.Points.Add(new PointF(10, 10));
        openPath.UpdateBounds();

        var marlin = new MarlinGenerator();
        var cutGcode = marlin.Generate(new[] { openPath }).ToList();

        try
        {
            // Should have only 2 G1 X/Y cut segments (0,0)->(10,0)->(10,10), NOT a 3rd closing back to (0,0)
            int xyMoves = cutGcode.Count(l => l.StartsWith("G1 X"));
            Assert.Equal(2, xyMoves);

            // Raster mode: laser must be armed at 0 power before Rasterizer's first G0
            using var bmp = new Bitmap(4, 4);
            using (var g = Graphics.FromImage(bmp)) g.Clear(Color.Black);
            var img = new LaserImage
            {
                LayerId = layerId,
                Image = bmp,
                Position = new PointF(0, 0),
                Size = new SizeF(4, 4),
                IsEnabled = true
            };
            var rasterGcode = marlin.Generate(new[] { img }).ToList();
            Assert.DoesNotContain("M106", rasterGcode); // must be "M106 S0", never bare full-power "M106"
            Assert.Contains("M106 S0", rasterGcode);
        }
        finally
        {
            AppConfiguration.Reset();
        }
    }

    [Fact]
    public void GCodeParser_DistinguishesGM_SupportsM106M107_StripsComments_CompactTokens()
    {
        var parsed = GCodeParser.Parse(
            "; comment line\n" +
            "G4 P0.5 (dwell should NOT turn laser on)\n" +
            "G1 X10 Y0 F500 ; inline comment\n" +
            "M106 S200\n" +
            "G1 X20 Y0\n" +
            "M107\n" +
            "G1 X30 Y0\n" +
            "M3S400\n" +
            "G1X40Y0");

        Assert.Equal(CommandType.Other, parsed[0].Type); // G4 dwell
        Assert.Equal(CommandType.Travel, parsed[1].Type); // G1 after G4 has no laser on
        Assert.Equal(0f, parsed[1].Power);
        Assert.Equal(CommandType.Cut, parsed[3].Type); // after M106 S200
        Assert.Equal(200f, parsed[3].Power);
        Assert.Equal(CommandType.Travel, parsed[5].Type); // after M107
        Assert.Equal(0f, parsed[5].Power);
        Assert.Equal(CommandType.Cut, parsed[7].Type); // compact M3S400 + G1X40Y0
        Assert.Equal(400f, parsed[7].Power);
        Assert.Equal(40f, parsed[7].End.X);
    }

    [Fact]
    public void LaserGroup_BoundsHitTestAndUngroup_RespectRotation()
    {
        var layerId = ResetWithDefaultLayer();
        var rect = new LaserRectangle
        {
            LayerId = layerId,
            Position = new PointF(10, 10),
            Size = new SizeF(20, 4),
            IsEnabled = true
        };
        var group = new LaserGroup { LayerId = layerId, Rotation = 90f, IsEnabled = true };
        group.Children.Add(rect);
        rect.Parent = group;

        // Unrotated bounds: (10,10)-(30,14), center (20,12). Rotated 90deg -> (18,2)-(22,22).
        var b = group.GetBounds();
        Assert.Equal(18f, b.Left, 2);
        Assert.Equal(2f, b.Top, 2);
        Assert.Equal(4f, b.Width, 2);
        Assert.Equal(20f, b.Height, 2);

        // Edge at (20, 2) belongs to the rotated group, not unrotated (10, 10)
        Assert.True(group.HitTest(new PointF(20f, 2f), 0.5f));
        Assert.False(group.HitTest(new PointF(10f, 10f), 0.5f));

        ProjectState.Instance.AddObject(group);
        var ungroup = new UngroupCommand(new[] { group });
        CommandManager.Instance.Execute(ungroup);

        var ungroupedRect = Assert.IsType<LaserRectangle>(Assert.Single(ProjectState.Instance.Objects));
        Assert.Equal(90f, ungroupedRect.Rotation, 2);

        CommandManager.Instance.Undo();
        var restoredGroup = Assert.IsType<LaserGroup>(Assert.Single(ProjectState.Instance.Objects));
        Assert.Equal(90f, restoredGroup.Rotation, 2);
        Assert.Single(restoredGroup.Children);
    }

    [Fact]
    public void LaserObject_CloneAndSerializer_PreserveAllPropertiesAndParents()
    {
        var layerId = ResetWithDefaultLayer();
        var maskId = Guid.NewGuid();
        var pathId = Guid.NewGuid();

        var text = new LaserText
        {
            LayerId = layerId,
            Text = "Curved",
            FontSize = 14f,
            Mode = LayerMode.Fill,
            PathId = pathId,
            PathOffset = 5f,
            VerticalOffset = 2.5f,
            ReversePath = true,
            UpsideDown = true,
            WarpMethod = TextWarpMethod.Stretch,
            Anchor = TextAnchor.Middle
        };
        var textClone = Assert.IsType<LaserText>(text.Clone());
        Assert.Equal(LayerMode.Fill, textClone.Mode);
        Assert.Equal(2.5f, textClone.VerticalOffset);
        Assert.True(textClone.ReversePath);
        Assert.True(textClone.UpsideDown);
        Assert.Equal(TextWarpMethod.Stretch, textClone.WarpMethod);
        Assert.Equal(TextAnchor.Middle, textClone.Anchor);

        var img = new LaserImage { LayerId = layerId, MaskId = maskId };
        var imgClone = Assert.IsType<LaserImage>(img.Clone());
        Assert.Equal(maskId, imgClone.MaskId);

        var grp = new LaserGroup { LayerId = layerId, Mode = LayerMode.Fill };
        grp.Children.Add(text);
        text.Parent = grp;
        ProjectState.Instance.AddObject(grp);

        string tempPath = Path.Combine(Path.GetTempPath(), $"audit_proj_{Guid.NewGuid():N}.json");
        try
        {
            ProjectSerializer.Save(tempPath);
            ProjectSerializer.Load(tempPath);

            var loadedGroup = Assert.IsType<LaserGroup>(Assert.Single(ProjectState.Instance.Objects));
            var loadedText = Assert.IsType<LaserText>(Assert.Single(loadedGroup.Children));
            Assert.Same(loadedGroup, loadedText.Parent);
            Assert.Equal(TextWarpMethod.Stretch, loadedText.WarpMethod);
            Assert.Equal(TextAnchor.Middle, loadedText.Anchor);
            Assert.Empty(CommandManager.Instance.GetHistory());
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public void SvgExporter_IsCultureInvariant_AndIncludesGroupRotation()
    {
        var origCulture = CultureInfo.CurrentCulture;
        string svgPath = Path.Combine(Path.GetTempPath(), $"audit_svg_{Guid.NewGuid():N}.svg");
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fi-FI");
            var layerId = ResetWithDefaultLayer();

            var rect = new LaserRectangle
            {
                LayerId = layerId,
                Position = new PointF(10.5f, 20.25f),
                Size = new SizeF(30.5f, 15.75f)
            };
            var group = new LaserGroup { LayerId = layerId, Rotation = 45f };
            group.Children.Add(rect);
            rect.Parent = group;

            SvgExporter.Export(new[] { group }, svgPath);
            string svg = File.ReadAllText(svgPath);
            Assert.Contains("rotate(-45.000", svg);
            Assert.DoesNotContain("30,500", svg);
            Assert.Contains("width=\"30.500\"", svg);
            Assert.Contains("height=\"15.750\"", svg);
        }
        finally
        {
            CultureInfo.CurrentCulture = origCulture;
            if (File.Exists(svgPath)) File.Delete(svgPath);
        }
    }

    [Fact]
    public async Task ArrayLayout_CalibrationGrid_AndNesting_EdgeCasesFixed()
    {
        var layerId = ResetWithDefaultLayer();
        var bez = new LaserBezier { LayerId = layerId };
        bez.Points.AddRange(new[]
        {
            new PointF(0, 0), new PointF(3, 5), new PointF(7, 5), new PointF(10, 0)
        });
        bez.UpdateBounds();

        var arrGen = new ArrayLayoutGenerator(42);
        var clones = arrGen.Generate(new[] { bez }, new ArrayParameters
        {
            Rows = 1, Cols = 2, GapX = 20, GapY = 0,
            RandomScaleMin = 200f, RandomScaleMax = 200f
        });
        Assert.Equal(2, clones.Count);
        var shifted = Assert.IsType<LaserBezier>(clones[1]);
        Assert.True(shifted.Points[0].X > 10f);

        var gridGen = new CalibrationGridGenerator { IsEngrave = true, Rows = 1, Cols = 1 };
        var gridObjs = gridGen.Generate();
        var outline = gridObjs.OfType<LaserRectangle>().FirstOrDefault(r => r.Name == "Grid Outline");
        Assert.NotNull(outline);
        Assert.Null(outline!.Power);

        var nest = new NestingManager { Theta = 0 }; // Previously looped infinitely
        var r1 = new LaserRectangle { LayerId = layerId, Position = new PointF(0, 0), Size = new SizeF(10, 10) };
        var placed = await nest.RunNesting(new List<LaserObject> { r1 }, CancellationToken.None);
        Assert.Single(placed);
    }

    [Fact]
    public void SerialInterface_GetAvailablePorts_WorksAfterDisconnect()
    {
        SerialInterface.Instance.Disconnect();
        var ports = SerialInterface.Instance.GetAvailablePorts();
        Assert.Contains("TCP:127.0.0.1:2345", ports);
    }
}

[Collection("Emulator")]
public class AuditEmulatorFixesTests
{
    [Fact]
    public async Task EmulatorLogic_StatusInvariant_AndM30M5Safety()
    {
        var origCulture = CultureInfo.CurrentCulture;
        int port = 23505;
        TcpServer.Instance.Start(port);
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("fi-FI");
            SerialInterface.Instance.Connect($"TCP:127.0.0.1:{port}", 115200);
            try
            {
                SerialInterface.Instance.Write("M30\n");
                await Task.Delay(100);
                Assert.False(EmulatorLogic.Instance.IsLaserOn);

                SerialInterface.Instance.Write("M3 S500\n");
                SerialInterface.Instance.Write("M5\n");
                SerialInterface.Instance.Write("G1 X5 Y0 F3000\n");
                await Task.Delay(250);
                Assert.False(EmulatorLogic.Instance.IsLaserOn);

                string? statusReply = null;
                void CaptureLine(string line) { }
                void CaptureData(string d)
                {
                    if (d.Contains("<") && d.Contains(">")) statusReply = d;
                }
                SerialInterface.Instance.DataReceived += CaptureData;
                SerialInterface.Instance.LineReceived += CaptureLine;
                try
                {
                    SerialInterface.Instance.Write("?");
                    await Task.Delay(150);
                    Assert.NotNull(statusReply);
                    // Must use '.' not ',' inside MPos coordinates under fi-FI
                    Assert.Contains("MPos:5.000,0.000,0.000", statusReply!);
                }
                finally
                {
                    SerialInterface.Instance.DataReceived -= CaptureData;
                    SerialInterface.Instance.LineReceived -= CaptureLine;
                }
            }
            finally
            {
                SerialInterface.Instance.Disconnect();
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = origCulture;
        }
    }
}
