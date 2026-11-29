/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using Xunit;
using grbl_burn_em.Data;
using System.IO;
using System.Linq;
using System.Drawing;
using System;
using System.Collections.Generic;

namespace grbl_burn_em.Tests;

public class SvgImporterTests : IDisposable
{
    private readonly List<string> _tempFiles = new();

    private string CreateSvgFile(string content)
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + ".svg");
        File.WriteAllText(path, content);
        _tempFiles.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var file in _tempFiles)
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }

    [Fact]
    public void TestViewBoxScaling_Mm()
    {
        string svg = @"<svg width=""100mm"" height=""100mm"" viewBox=""0 0 50 50"" xmlns=""http://www.w3.org/2000/svg""><rect x=""10"" y=""10"" width=""20"" height=""20"" /></svg>";
        string file = CreateSvgFile(svg);

        var objects = SvgImporter.Import(file);

        Assert.Single(objects);
        var obj = objects[0];

        Assert.Equal(40, obj.Size.Width, 2);
        Assert.Equal(40, obj.Size.Height, 2);
        Assert.Equal(20, obj.Position.X, 2);
        Assert.Equal(40, obj.Position.Y, 2);
    }

    [Fact]
    public void TestUnitParsing()
    {
        string svg = @"<svg width=""100mm"" height=""100mm"" xmlns=""http://www.w3.org/2000/svg"">
            <rect id=""mm"" width=""10mm"" height=""10"" x=""0"" y=""0"" />
            <rect id=""in"" width=""1in"" height=""10"" x=""0"" y=""20"" />
            <rect id=""px"" width=""96px"" height=""10"" x=""0"" y=""40"" />
        </svg>";

        var objs = SvgImporter.Import(CreateSvgFile(svg));

        Assert.Equal(3, objs.Count);

        var r_mm = objs[0];
        var r_in = objs[1];
        var r_px = objs[2];

        Assert.Equal(10.0, r_mm.Size.Width, 1);
        Assert.Equal(25.4, r_in.Size.Width, 1);
        Assert.Equal(25.4, r_px.Size.Width, 1);
    }

    [Fact]
    public void TestObjectTypes_Rect()
    {
        string svg = @"<svg width=""100"" height=""100"" xmlns=""http://www.w3.org/2000/svg""><rect x=""10"" y=""10"" width=""20"" height=""30"" /></svg>";
        string file = CreateSvgFile(svg);
        var objs = SvgImporter.Import(file);
        Assert.Single(objs);
        var r = objs[0];
        Assert.Equal(5.29, r.Size.Width, 2);
    }

    [Fact]
    public void TestCircle()
    {
        string svg = @"<svg width=""100"" height=""100"" xmlns=""http://www.w3.org/2000/svg""><circle cx=""50"" cy=""50"" r=""20"" /></svg>";
        var objs = SvgImporter.Import(CreateSvgFile(svg));
        Assert.Single(objs);
        var c = objs[0];
        Assert.Equal(40 * (25.4 / 96), c.Size.Width, 1);
    }

    [Fact]
    public void TestPath()
    {
        string svg = @"<svg width=""100"" height=""100"" xmlns=""http://www.w3.org/2000/svg""><path d=""M10 10 L 30 10 L 30 30 Z"" /></svg>";
        var objs = SvgImporter.Import(CreateSvgFile(svg));
        Assert.Single(objs);
        Assert.Equal(20 * (25.4 / 96), objs[0].Size.Width, 1);
    }

    [Fact]
    public void TestGroupingInternalTransforms()
    {
        string svg = @"<svg width=""100"" height=""100"" xmlns=""http://www.w3.org/2000/svg"">
          <g transform=""translate(10, 10)"">
            <rect x=""0"" y=""0"" width=""10"" height=""10"" />
          </g>
        </svg>";

        var objs = SvgImporter.Import(CreateSvgFile(svg));
        var obj = objs[0];

        float scale = 25.4f / 96.0f;
        Assert.Equal(10 * scale, obj.Position.X, 2);
        Assert.Equal(80 * scale, obj.Position.Y, 2);
    }

    [Fact]
    public void TestHiddenElementsStayHidden()
    {
        string svg = @"<svg width=""200"" height=""200"" xmlns=""http://www.w3.org/2000/svg"">
            <style>
                .cssHidden { display: none; }
                #idZeroOpacity { opacity: 0; }
                .noPaint { fill: none; stroke: none; }
            </style>
            <defs>
                <rect id=""InDefs"" x=""0"" y=""0"" width=""20"" height=""20"" />
                <clipPath id=""ZeroClip""><rect x=""0"" y=""0"" width=""0"" height=""0"" /></clipPath>
                <mask id=""MaskDef""><rect x=""0"" y=""0"" width=""20"" height=""20"" /></mask>
                <symbol id=""SymDef""><rect x=""0"" y=""0"" width=""10"" height=""10"" /></symbol>
            </defs>
            <rect id=""DispNone"" display=""none"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <g display=""none""><rect id=""InDispNoneGroup"" x=""0"" y=""0"" width=""10"" height=""10"" /></g>
            <rect id=""VisHidden"" visibility=""hidden"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <rect id=""VisCollapse"" visibility=""collapse"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <rect id=""ZeroOpacity"" opacity=""0"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <g opacity=""0""><rect id=""InZeroOpacityGroup"" x=""0"" y=""0"" width=""10"" height=""10"" /></g>
            <rect id=""ZeroFillOp"" fill-opacity=""0"" stroke=""none"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <rect id=""ZeroStrokeW"" fill=""none"" stroke=""black"" stroke-width=""0"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <rect id=""RgbaClear"" fill=""rgba(0,0,0,0)"" stroke=""#00000000"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <rect id=""CssHidden"" class=""cssHidden"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <rect id=""idZeroOpacity"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <rect id=""CssNoPaint"" class=""noPaint"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <rect id=""StyleOverride"" fill=""black"" style=""fill:none;stroke:none"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <g fill=""none"" stroke=""none""><rect id=""InheritedNoPaint"" x=""0"" y=""0"" width=""10"" height=""10"" /></g>
            <rect id=""ZeroClipped"" clip-path=""url(#ZeroClip)"" x=""0"" y=""0"" width=""10"" height=""10"" />
            <text id=""HiddenText"" x=""10"" y=""20"" opacity=""0"">InvisibleText</text>
            <text id=""NoPaintText"" x=""10"" y=""20"" fill=""none"" stroke=""none"">UnpaintedText</text>

            <rect id=""VisibleRect"" x=""50"" y=""50"" width=""30"" height=""20"" />
        </svg>";

        var objs = SvgImporter.Import(CreateSvgFile(svg));

        Assert.Single(objs);
        Assert.Equal("VisibleRect", objs[0].Name);
    }

    [Fact]
    public void TestVisibilityOverrideInHiddenGroup()
    {
        string svg = @"<svg width=""100"" height=""100"" xmlns=""http://www.w3.org/2000/svg"">
            <g visibility=""hidden"">
                <rect id=""StillHidden"" x=""0"" y=""0"" width=""10"" height=""10"" />
                <rect id=""RevealedChild"" visibility=""visible"" x=""20"" y=""20"" width=""15"" height=""15"" />
            </g>
        </svg>";

        var objs = SvgImporter.Import(CreateSvgFile(svg));

        Assert.Single(objs);
        Assert.Equal("RevealedChild", objs[0].Name);
    }

    [Fact]
    public void TestUseAndSymbolInstantiation()
    {
        string svg = @"<svg width=""100mm"" height=""100mm"" viewBox=""0 0 100 100"" xmlns=""http://www.w3.org/2000/svg"">
            <defs>
                <rect id=""Box"" x=""0"" y=""0"" width=""10"" height=""10"" />
                <symbol id=""Sym"" viewBox=""0 0 20 20"">
                    <rect id=""SymRect"" x=""0"" y=""0"" width=""10"" height=""10"" />
                </symbol>
            </defs>
            <use href=""#Box"" x=""15"" y=""25"" />
            <use href=""#Sym"" x=""40"" y=""10"" width=""40"" height=""40"" />
        </svg>";

        var objs = SvgImporter.Import(CreateSvgFile(svg));

        Assert.Equal(2, objs.Count);
        Assert.Equal(15, objs[0].Position.X, 1);
        Assert.Equal(65, objs[0].Position.Y, 1);
        Assert.Equal(10, objs[0].Size.Width, 1);

        Assert.Equal(40, objs[1].Position.X, 1);
        Assert.Equal(70, objs[1].Position.Y, 1);
        Assert.Equal(20, objs[1].Size.Width, 1);
    }

    [Fact]
    public void TestRoundedRectAndCompactArcAndSmoothCurve()
    {
        string svg = @"<svg width=""100mm"" height=""100mm"" viewBox=""0 0 100 100"" xmlns=""http://www.w3.org/2000/svg"">
            <rect id=""Rounded"" x=""0"" y=""0"" width=""40"" height=""30"" rx=""5"" ry=""5"" />
            <path id=""CompactArc"" d=""M 0 0 A 10 10 0 0120 0"" fill=""none"" stroke=""black"" />
            <path id=""SmoothAfterLine"" d=""M 0 0 C 0 10 10 10 10 0 L 20 0 S 30 10 30 0"" fill=""none"" stroke=""black"" />
        </svg>";

        var objs = SvgImporter.Import(CreateSvgFile(svg));

        Assert.Equal(3, objs.Count);
        var rounded = Assert.IsType<LaserPath>(objs[0]);
        Assert.True(rounded.Points.Count > 5, $"Expected curved corners (>5 points), got {rounded.Points.Count}");

        var arc = Assert.IsType<LaserPath>(objs[1]);
        Assert.Equal(20, arc.Size.Width, 1);
        Assert.True(arc.Size.Height > 5, $"Expected semicircular arc height ~10, got {arc.Size.Height}");

        var smooth = Assert.IsType<LaserPath>(objs[2]);
        Assert.Equal(30, smooth.Size.Width, 1);
        Assert.True(smooth.Position.X >= -0.1f);
    }
}
