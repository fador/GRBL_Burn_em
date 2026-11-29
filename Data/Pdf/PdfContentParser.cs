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
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace grbl_burn_em.Data.Pdf
{
    [SupportedOSPlatform("windows")]
    public class PdfContentParser
    {
        private readonly PdfReader _reader;
        private readonly PdfDictionary _resources;
        private readonly int _recursionDepth;
        private readonly Dictionary<string, PdfFontInfo> _fontCache = new Dictionary<string, PdfFontInfo>();

        private class PdfFontInfo
        {
            public string BaseFont = "Arial";
            public bool IsWinAnsi;
            public int[]? Widths;
            public int FirstChar;
            public int LastChar;
            public int MissingWidth = 600;
        }

        public List<string> Warnings { get; } = new List<string>();

        // OCG State
        private bool _ocPropertiesLoaded = false;
        private bool _ocBaseStateOn = true;
        private readonly HashSet<PdfReference> _ocOnList = new HashSet<PdfReference>();
        private readonly HashSet<PdfReference> _ocOffList = new HashSet<PdfReference>();

        public class GraphicsState
        {
            public Matrix CTM { get; set; } = new Matrix();
            public Color StrokeColor { get; set; } = Color.Black;
            public Color FillColor { get; set; } = Color.Black;
            public string FillColorSpace { get; set; } = "DeviceGray";
            public string StrokeColorSpace { get; set; } = "DeviceGray";
            public float LineWidth { get; set; } = 1.0f;

            // Text State
            public float TextLeading { get; set; } = 0;
            public float TextRise { get; set; } = 0;
            public float TextCharSpacing { get; set; } = 0;
            public float TextWordSpacing { get; set; } = 0;
            public float TextHScale { get; set; } = 100;
            public PdfName? FontName { get; set; }
            public float FontSize { get; set; } = 12;
            public int RenderMode { get; set; } = 0;
            public float FillAlpha { get; set; } = 1.0f;
            public float StrokeAlpha { get; set; } = 1.0f;
            public Region? ClipRegion { get; set; } = null;

            public GraphicsState Clone()
            {
                return new GraphicsState
                {
                    CTM = CTM.Clone(),
                    StrokeColor = StrokeColor,
                    FillColor = FillColor,
                    FillColorSpace = FillColorSpace,
                    StrokeColorSpace = StrokeColorSpace,
                    LineWidth = LineWidth,
                    TextLeading = TextLeading,
                    TextRise = TextRise,
                    TextCharSpacing = TextCharSpacing,
                    TextWordSpacing = TextWordSpacing,
                    TextHScale = TextHScale,
                    FontName = FontName,
                    FontSize = FontSize,
                    RenderMode = RenderMode,
                    FillAlpha = FillAlpha,
                    StrokeAlpha = StrokeAlpha,
                    ClipRegion = ClipRegion?.Clone()
                };
            }
        }

        private readonly Stack<GraphicsState> _graphicsStack = new Stack<GraphicsState>();
        private GraphicsState _state;

        // Path Construction
        private PointF _currentPoint;
        private readonly GraphicsPath _currentPath;

        // Text Object State (Transient between BT...ET)
        private Matrix _textMatrix;
        private Matrix _textLineMatrix;
        private bool _isClipping = false;
        private readonly Stack<bool> _visibilityStack = new Stack<bool>();
        private bool _currentVisibility = true;

        public PdfContentParser(PdfReader reader, PdfDictionary resources, RectangleF mediaBox)
            : this(reader, resources, mediaBox, 0, null, true)
        {
        }

        internal PdfContentParser(
            PdfReader reader,
            PdfDictionary resources,
            RectangleF mediaBox,
            int recursionDepth,
            GraphicsState? initialState,
            bool initialVisibility)
        {
            _reader = reader;
            _resources = resources ?? new PdfDictionary();
            _recursionDepth = recursionDepth;
            _state = initialState ?? new GraphicsState();
            _currentVisibility = initialVisibility;

            if (initialState == null && mediaBox.Width > 0 && mediaBox.Height > 0)
            {
                _state.ClipRegion = new Region(mediaBox);
            }

            _currentPath = new GraphicsPath();
            _textMatrix = new Matrix();
            _textLineMatrix = new Matrix();
        }

        public List<LaserObject> Parse(byte[] contentBytes)
        {
            var tokenizer = new PdfTokenizer(contentBytes);
            var objects = new List<LaserObject>();
            var operands = new List<PdfObject>();

            int opCount = 0;
            while (!tokenizer.IsEOF)
            {
                var obj = tokenizer.ReadNextObject();
                if (obj == null) break;

                if (obj is PdfKeyword kw)
                {
                    opCount++;
                    ProcessOperator(kw.Keyword, operands, objects);
                    operands.Clear();
                }
                else
                {
                    operands.Add(obj);
                }
            }

            if (objects.Count == 0 && opCount > 0)
            {
                Warnings.Add($"Parsed {opCount} operators but created 0 objects. (Possible invisible content, clipping, or unhandled painting ops).");
            }
            else if (objects.Count == 0 && operands.Count > 0 && opCount == 0)
            {
                Warnings.Add($"Parsed {operands.Count} tokens (numbers/names) but found 0 operators. Content stream might be malformed or missing keywords.");
            }

            return objects;
        }

        private void ProcessOperator(string op, List<PdfObject> operands, List<LaserObject> objects)
        {
            switch (op)
            {
                // --- Graphics State ---
                case "q":
                    _graphicsStack.Push(_state.Clone());
                    break;
                case "Q":
                    if (_graphicsStack.Count > 0) _state = _graphicsStack.Pop();
                    break;
                case "cm":
                    if (operands.Count == 6)
                    {
                        float a = (float)GetNum(operands[0]);
                        float b = (float)GetNum(operands[1]);
                        float c = (float)GetNum(operands[2]);
                        float d = (float)GetNum(operands[3]);
                        float e = (float)GetNum(operands[4]);
                        float f = (float)GetNum(operands[5]);
                        using var m = new Matrix(a, b, c, d, e, f);
                        _state.CTM.Multiply(m, MatrixOrder.Prepend);
                    }
                    break;
                case "w":
                    if (operands.Count == 1) _state.LineWidth = (float)GetNum(operands[0]);
                    break;

                // --- Path Construction ---
                case "m":
                    if (operands.Count == 2)
                    {
                        float x = (float)GetNum(operands[0]);
                        float y = (float)GetNum(operands[1]);
                        _currentPoint = new PointF(x, y);
                        _currentPath.StartFigure();
                    }
                    break;
                case "l":
                    if (operands.Count == 2)
                    {
                        float x = (float)GetNum(operands[0]);
                        float y = (float)GetNum(operands[1]);
                        var nextPt = new PointF(x, y);
                        _currentPath.AddLine(_currentPoint, nextPt);
                        _currentPoint = nextPt;
                    }
                    break;
                case "c":
                    if (operands.Count == 6)
                    {
                        float x1 = (float)GetNum(operands[0]);
                        float y1 = (float)GetNum(operands[1]);
                        float x2 = (float)GetNum(operands[2]);
                        float y2 = (float)GetNum(operands[3]);
                        float x3 = (float)GetNum(operands[4]);
                        float y3 = (float)GetNum(operands[5]);
                        var endPt = new PointF(x3, y3);
                        _currentPath.AddBezier(_currentPoint, new PointF(x1, y1), new PointF(x2, y2), endPt);
                        _currentPoint = endPt;
                    }
                    break;
                case "v":
                    if (operands.Count == 4)
                    {
                        float x2 = (float)GetNum(operands[0]);
                        float y2 = (float)GetNum(operands[1]);
                        float x3 = (float)GetNum(operands[2]);
                        float y3 = (float)GetNum(operands[3]);
                        var endPt = new PointF(x3, y3);
                        _currentPath.AddBezier(_currentPoint, _currentPoint, new PointF(x2, y2), endPt);
                        _currentPoint = endPt;
                    }
                    break;
                case "y":
                    if (operands.Count == 4)
                    {
                        float x1 = (float)GetNum(operands[0]);
                        float y1 = (float)GetNum(operands[1]);
                        float x3 = (float)GetNum(operands[2]);
                        float y3 = (float)GetNum(operands[3]);
                        var endPt = new PointF(x3, y3);
                        _currentPath.AddBezier(_currentPoint, new PointF(x1, y1), endPt, endPt);
                        _currentPoint = endPt;
                    }
                    break;
                case "re":
                    if (operands.Count == 4)
                    {
                        float x = (float)GetNum(operands[0]);
                        float y = (float)GetNum(operands[1]);
                        float w = (float)GetNum(operands[2]);
                        float h = (float)GetNum(operands[3]);
                        if (w < 0) { x += w; w = -w; }
                        if (h < 0) { y += h; h = -h; }

                        _currentPath.StartFigure();
                        if (w > 0 && h > 0)
                        {
                            _currentPath.AddRectangle(new RectangleF(x, y, w, h));
                        }
                        else if (w > 0 || h > 0)
                        {
                            _currentPath.AddLine(x, y, x + w, y + h);
                        }
                        _currentPoint = new PointF(x, y);
                    }
                    break;
                case "h":
                    _currentPath.CloseFigure();
                    break;

                // --- Path Painting (also consumes pending W/W* clip AFTER painting) ---
                case "S":
                case "s":
                    if (op == "s") _currentPath.CloseFigure();
                    AddPathObject(objects, fill: false, stroke: true);
                    if (_isClipping) UpdateClipBounds();
                    _currentPath.Reset();
                    break;
                case "f":
                case "F":
                case "f*":
                    AddPathObject(objects, fill: true, stroke: false);
                    if (_isClipping) UpdateClipBounds();
                    _currentPath.Reset();
                    break;
                case "B":
                case "B*":
                case "b":
                case "b*":
                    if (op == "b" || op == "b*") _currentPath.CloseFigure();
                    AddPathObject(objects, fill: true, stroke: true);
                    if (_isClipping) UpdateClipBounds();
                    _currentPath.Reset();
                    break;
                case "W":
                    _isClipping = true;
                    _currentPath.FillMode = FillMode.Winding;
                    break;
                case "W*":
                    _isClipping = true;
                    _currentPath.FillMode = FillMode.Alternate;
                    break;
                case "n":
                    if (_isClipping) UpdateClipBounds();
                    _currentPath.Reset();
                    break;

                // --- Text Objects ---
                case "BT":
                    _textMatrix = new Matrix();
                    _textLineMatrix = new Matrix();
                    break;
                case "ET":
                    break;
                case "Tf":
                    if (operands.Count == 2)
                    {
                        var fontName = operands[0] as PdfName;
                        float size = (float)GetNum(operands[1]);
                        _state.FontName = fontName;
                        _state.FontSize = size;
                    }
                    break;
                case "Td":
                    if (operands.Count == 2)
                    {
                        float tx = (float)GetNum(operands[0]);
                        float ty = (float)GetNum(operands[1]);
                        _textLineMatrix.Translate(tx, ty, MatrixOrder.Prepend);
                        _textMatrix = _textLineMatrix.Clone();
                    }
                    break;
                case "TD":
                    if (operands.Count == 2)
                    {
                        float tx = (float)GetNum(operands[0]);
                        float ty = (float)GetNum(operands[1]);
                        _state.TextLeading = -ty;
                        _textLineMatrix.Translate(tx, ty, MatrixOrder.Prepend);
                        _textMatrix = _textLineMatrix.Clone();
                    }
                    break;
                case "TL":
                    if (operands.Count == 1) _state.TextLeading = (float)GetNum(operands[0]);
                    break;
                case "T*":
                    _textLineMatrix.Translate(0, -_state.TextLeading, MatrixOrder.Prepend);
                    _textMatrix = _textLineMatrix.Clone();
                    break;
                case "Tc":
                    if (operands.Count == 1) _state.TextCharSpacing = (float)GetNum(operands[0]);
                    break;
                case "Tw":
                    if (operands.Count == 1) _state.TextWordSpacing = (float)GetNum(operands[0]);
                    break;
                case "Ts":
                    if (operands.Count == 1) _state.TextRise = (float)GetNum(operands[0]);
                    break;
                case "\"":
                    if (operands.Count == 3)
                    {
                        _state.TextWordSpacing = (float)GetNum(operands[0]);
                        _state.TextCharSpacing = (float)GetNum(operands[1]);
                        _textLineMatrix.Translate(0, -_state.TextLeading, MatrixOrder.Prepend);
                        _textMatrix = _textLineMatrix.Clone();
                        if (operands[2] is PdfString s) AddTextObject(s.Value, objects);
                    }
                    break;
                case "'":
                    if (operands.Count == 1 && operands[0] is PdfString s2)
                    {
                        _textLineMatrix.Translate(0, -_state.TextLeading, MatrixOrder.Prepend);
                        _textMatrix = _textLineMatrix.Clone();
                        AddTextObject(s2.Value, objects);
                    }
                    break;
                case "Tr":
                    if (operands.Count == 1) _state.RenderMode = (int)GetNum(operands[0]);
                    break;
                case "Tz":
                    if (operands.Count == 1) _state.TextHScale = (float)GetNum(operands[0]);
                    break;
                case "Tm":
                    if (operands.Count == 6)
                    {
                        float a = (float)GetNum(operands[0]);
                        float b = (float)GetNum(operands[1]);
                        float c = (float)GetNum(operands[2]);
                        float d = (float)GetNum(operands[3]);
                        float e = (float)GetNum(operands[4]);
                        float f = (float)GetNum(operands[5]);
                        _textLineMatrix = new Matrix(a, b, c, d, e, f);
                        _textMatrix = _textLineMatrix.Clone();
                    }
                    break;
                case "Tj":
                    if (operands.Count == 1 && operands[0] is PdfString str)
                    {
                        AddTextObject(str.Value, objects);
                    }
                    break;
                case "TJ":
                    if (operands.Count == 1 && operands[0] is PdfArray arr)
                    {
                        foreach (var item in arr.Items)
                        {
                            if (item is PdfString s)
                            {
                                AddTextObject(s.Value, objects);
                            }
                            else if (item is PdfNumber n)
                            {
                                float spacing = (float)n.RealValue;
                                float tx = (-spacing / 1000f) * _state.FontSize * (_state.TextHScale / 100f);
                                _textMatrix.Translate(tx, 0, MatrixOrder.Prepend);
                            }
                        }
                    }
                    else if (operands.Count == 1 && operands[0] is PdfString strOne)
                    {
                        AddTextObject(strOne.Value, objects);
                    }
                    break;

                // --- Color Operators ---
                case "cs":
                    if (operands.Count >= 1 && operands[0] is PdfName fillCs)
                        _state.FillColorSpace = fillCs.Name;
                    break;
                case "CS":
                    if (operands.Count >= 1 && operands[0] is PdfName strokeCs)
                        _state.StrokeColorSpace = strokeCs.Name;
                    break;
                case "g":
                    if (operands.Count >= 1) SetColor(operands, false, "DeviceGray");
                    break;
                case "G":
                    if (operands.Count >= 1) SetColor(operands, true, "DeviceGray");
                    break;
                case "rg":
                    if (operands.Count >= 3) SetColor(operands, false, "DeviceRGB");
                    break;
                case "RG":
                    if (operands.Count >= 3) SetColor(operands, true, "DeviceRGB");
                    break;
                case "k":
                    if (operands.Count >= 4) SetColor(operands, false, "DeviceCMYK");
                    break;
                case "K":
                    if (operands.Count >= 4) SetColor(operands, true, "DeviceCMYK");
                    break;
                case "sc":
                case "scn":
                    SetColorFromComponents(operands, false, _state.FillColorSpace);
                    break;
                case "SC":
                case "SCN":
                    SetColorFromComponents(operands, true, _state.StrokeColorSpace);
                    break;

                case "gs":
                    if (operands.Count == 1 && operands[0] is PdfName gsName)
                    {
                        ProcessExtGState(gsName);
                    }
                    break;

                // --- Images / Form XObjects ---
                case "Do":
                    if (operands.Count == 1 && operands[0] is PdfName name)
                    {
                        ProcessXObject(name, objects);
                    }
                    break;

                // --- Optional Content (Layers / Marked Content) ---
                case "BMC":
                    _visibilityStack.Push(_currentVisibility);
                    break;
                case "BDC":
                    ProcessBDC(operands);
                    break;
                case "EMC":
                    if (_visibilityStack.Count > 0)
                    {
                        _currentVisibility = _visibilityStack.Pop();
                    }
                    break;

                default:
                    if (!IsIgnoredStateOperator(op))
                    {
                        Warnings.Add($"Unhandled operator: {op}");
                    }
                    break;
            }
        }

        private void AddPathObject(List<LaserObject> objects, bool fill, bool stroke)
        {
            if (!_currentVisibility) return;
            if (_currentPath.PointCount == 0) return;

            bool visibleFill = fill && _state.FillAlpha >= 0.05f && !IsWhite(_state.FillColor);
            bool visibleStroke = stroke && _state.StrokeAlpha >= 0.05f && !IsWhite(_state.StrokeColor);
            if (!visibleFill && !visibleStroke) return;

            using var transformedPath = (GraphicsPath)_currentPath.Clone();
            transformedPath.Transform(_state.CTM);

            if (_state.ClipRegion != null)
            {
                if (IsClipRegionEmpty(_state.ClipRegion)) return;

                RectangleF bounds = transformedPath.GetBounds();
                if (bounds.Width < 0.05f) bounds.Inflate(0.05f, 0f);
                if (bounds.Height < 0.05f) bounds.Inflate(0f, 0.05f);
                if (!_state.ClipRegion.IsVisible(bounds)) return;
            }

            transformedPath.Flatten();
            if (transformedPath.PointCount < 2) return;

            var points = transformedPath.PathPoints;
            var types = transformedPath.PathTypes;

            var currentSubpath = new List<PointF>();

            for (int i = 0; i < points.Length; i++)
            {
                byte type = types[i];
                bool isStart = (type & 0x07) == 0;
                bool isClose = (type & 0x80) != 0;

                if (isStart)
                {
                    if (currentSubpath.Count > 1)
                    {
                        var lp = new LaserPath();
                        lp.Points = new List<PointF>(currentSubpath);
                        lp.UpdateBounds();
                        objects.Add(lp);
                    }
                    currentSubpath.Clear();
                }

                currentSubpath.Add(points[i]);

                if (isClose && currentSubpath.Count > 0)
                {
                    var start = currentSubpath[0];
                    var end = currentSubpath[^1];
                    if (start != end)
                    {
                        currentSubpath.Add(start);
                    }
                }
            }

            if (currentSubpath.Count > 1)
            {
                var lp = new LaserPath();
                lp.Points = new List<PointF>(currentSubpath);
                lp.UpdateBounds();
                objects.Add(lp);
            }
        }

        private void AddTextObject(string text, List<LaserObject> objects)
        {
            PdfFontInfo fontInfo = ResolveCurrentFont();

            string decodedText = text;
            if (fontInfo.IsWinAnsi && !string.IsNullOrEmpty(text))
            {
                try
                {
                    byte[] raw = new byte[text.Length];
                    for (int i = 0; i < text.Length; i++) raw[i] = (byte)text[i];
                    decodedText = Encoding.GetEncoding("iso-8859-1").GetString(raw);
                }
                catch { }
            }

            float totalWidth = !string.IsNullOrEmpty(text)
                ? GetTextWidth(text, fontInfo, _state.FontSize, _state.TextHScale)
                : 0f;

            // Advance text matrix even when current text is hidden/invisible so subsequent visible TJ/Tj pieces keep exact X
            PointF[] pts = new PointF[] { new PointF(0, _state.TextRise) };
            _textMatrix.TransformPoints(pts);
            _state.CTM.TransformPoints(pts);

            using var combinedMat = _state.CTM.Clone();
            combinedMat.Multiply(_textMatrix, MatrixOrder.Prepend);

            _textMatrix.Translate(totalWidth, 0, MatrixOrder.Prepend);

            if (!_currentVisibility) return;
            if (string.IsNullOrWhiteSpace(decodedText)) return;

            // Visibility Checks
            if (_state.RenderMode == 3) return; // Invisible
            if (_state.RenderMode == 7) return; // Clip Only

            bool isFilled = (_state.RenderMode == 0 || _state.RenderMode == 2 || _state.RenderMode == 4 || _state.RenderMode == 6);
            bool isStroked = (_state.RenderMode == 1 || _state.RenderMode == 2 || _state.RenderMode == 5 || _state.RenderMode == 6);

            bool visibleFill = isFilled && _state.FillAlpha >= 0.05f && !IsWhite(_state.FillColor);
            bool visibleStroke = isStroked && _state.StrokeAlpha >= 0.05f && !IsWhite(_state.StrokeColor);
            if (!visibleFill && !visibleStroke) return;

            if (Math.Abs(_state.TextHScale) < 0.1f) return;

            if (_state.ClipRegion != null)
            {
                if (IsClipRegionEmpty(_state.ClipRegion)) return;
                if (!_state.ClipRegion.IsVisible(pts[0])) return;
            }

            float tmScaleY = (float)Math.Sqrt(combinedMat.Elements[2] * combinedMat.Elements[2] + combinedMat.Elements[3] * combinedMat.Elements[3]);
            if (tmScaleY == 0) tmScaleY = 1.0f;

            float effectiveFontSize = _state.FontSize * tmScaleY;
            if (effectiveFontSize < 0.5f) return;

            float rotation = (float)(Math.Atan2(combinedMat.Elements[1], combinedMat.Elements[0]) * (180.0 / Math.PI));

            var lt = new LaserText
            {
                Text = decodedText,
                Position = pts[0],
                FontSize = effectiveFontSize,
                FontName = fontInfo.BaseFont ?? "Arial",
                Size = new SizeF(decodedText.Length * effectiveFontSize * 0.5f, effectiveFontSize),
                Rotation = rotation
            };

            objects.Add(lt);
        }

        private PdfFontInfo ResolveCurrentFont()
        {
            if (_state.FontName == null) return new PdfFontInfo { MissingWidth = 600 };

            string name = _state.FontName.Name;
            if (_fontCache.TryGetValue(name, out var cached)) return cached;

            var info = new PdfFontInfo { BaseFont = "Arial", MissingWidth = 600 };
            _fontCache[name] = info;

            if (_resources == null) return info;
            var fonts = _reader.Resolve(_resources.Get("Font")) as PdfDictionary;
            if (fonts == null) return info;

            var fontDict = _reader.Resolve(fonts.Get(name)) as PdfDictionary;
            if (fontDict == null) return info;

            var baseFont = _reader.Resolve(fontDict.Get("BaseFont")) as PdfName;
            if (baseFont != null)
            {
                string fn = baseFont.Name;
                if (fn.Contains('+')) fn = fn.Substring(fn.IndexOf('+') + 1);
                info.BaseFont = fn;
            }

            var encoding = _reader.Resolve(fontDict.Get("Encoding"));
            if (encoding is PdfName encName && encName.Name == "WinAnsiEncoding")
            {
                info.IsWinAnsi = true;
            }

            var firstCharObj = _reader.Resolve(fontDict.Get("FirstChar")) as PdfNumber;
            var lastCharObj = _reader.Resolve(fontDict.Get("LastChar")) as PdfNumber;
            var widthsObj = _reader.Resolve(fontDict.Get("Widths")) as PdfArray;

            if (firstCharObj != null && lastCharObj != null && widthsObj != null)
            {
                info.FirstChar = (int)firstCharObj.IntValue;
                info.LastChar = (int)lastCharObj.IntValue;
                info.Widths = widthsObj.Items
                    .Select(x => _reader.Resolve(x) is PdfNumber num ? (int)num.IntValue : info.MissingWidth)
                    .ToArray();
            }

            return info;
        }

        private float GetTextWidth(string text, PdfFontInfo font, float fontSize, float hScale)
        {
            float total = 0;
            float charSpace = _state.TextCharSpacing;
            float wordSpace = _state.TextWordSpacing;

            foreach (char c in text)
            {
                int w = font.MissingWidth;
                if (font.Widths != null)
                {
                    int code = (int)c;
                    if (code >= font.FirstChar && code <= font.LastChar)
                    {
                        int idx = code - font.FirstChar;
                        if (idx >= 0 && idx < font.Widths.Length) w = font.Widths[idx];
                    }
                }

                float glyphW = (w / 1000.0f * fontSize) + charSpace;
                if (c == ' ') glyphW += wordSpace;

                total += glyphW;
            }
            return total * (hScale / 100f);
        }

        private void ProcessXObject(PdfName name, List<LaserObject> objects)
        {
            if (!_currentVisibility) return;
            if (_resources == null) return;
            var xobjDict = _reader.Resolve(_resources.Get("XObject")) as PdfDictionary;
            if (xobjDict == null) return;

            var objRef = _reader.Resolve(xobjDict.Get(name.Name));
            if (objRef is not PdfStream stream) return;

            // Check Optional Content (/OC) attached directly to the XObject stream dictionary
            var rawOC = stream.Dictionary.Get("OC");
            if (rawOC != null)
            {
                var ocTarget = rawOC is PdfReference ? rawOC : _reader.Resolve(rawOC);
                if (ocTarget != null && !IsOCGVisible(ocTarget)) return;
            }

            var subtype = _reader.Resolve(stream.Dictionary.Get("Subtype")) as PdfName;
            if (subtype != null && subtype.Name == "Image")
            {
                if (_state.FillAlpha < 0.05f) return;

                int width = (int)((_reader.Resolve(stream.Dictionary.Get("Width")) as PdfNumber)?.IntValue ?? 0);
                int height = (int)((_reader.Resolve(stream.Dictionary.Get("Height")) as PdfNumber)?.IntValue ?? 0);

                if (width <= 0 || height <= 0)
                {
                    Warnings.Add($"Image XObject found but invalid Size: {width}x{height}");
                    return;
                }

                PointF[] corners = new PointF[] { new PointF(0, 0), new PointF(1, 0), new PointF(1, 1), new PointF(0, 1) };
                _state.CTM.TransformPoints(corners);

                float minX = corners.Min(p => p.X);
                float minY = corners.Min(p => p.Y);
                float maxX = corners.Max(p => p.X);
                float maxY = corners.Max(p => p.Y);

                var bounds = new RectangleF(minX, minY, maxX - minX, maxY - minY);
                if (_state.ClipRegion != null)
                {
                    if (IsClipRegionEmpty(_state.ClipRegion)) return;
                    if (!_state.ClipRegion.IsVisible(bounds)) return;
                }

                var li = new LaserImage
                {
                    Position = new PointF(minX, minY),
                    Size = new SizeF(maxX - minX, maxY - minY),
                    Rotation = 0
                };

                if (stream.Data != null && stream.Data.Length > 0)
                {
                    if (HasFilter(stream.Dictionary, "DCTDecode"))
                    {
                        try
                        {
                            using var ms = new MemoryStream(stream.Data);
                            using var decoded = new Bitmap(ms);
                            li.Image = new Bitmap(decoded);
                        }
                        catch (Exception ex)
                        {
                            Warnings.Add($"Failed to decode DCTDecode JPEG image: {ex.Message}");
                        }
                    }
                    else
                    {
                        DecodeRawRasterImage(stream, width, height, li);
                    }
                }

                objects.Add(li);
            }
            else if (subtype != null && subtype.Name == "Form")
            {
                if (_recursionDepth >= 16)
                {
                    Warnings.Add($"Skipped Form XObject '{name.Name}' (max nesting depth exceeded).");
                    return;
                }
                if (stream.Data == null || stream.Data.Length == 0) return;

                _graphicsStack.Push(_state.Clone());
                _visibilityStack.Push(_currentVisibility);

                try
                {
                    var matrixArr = _reader.Resolve(stream.Dictionary.Get("Matrix")) as PdfArray;
                    if (matrixArr != null && matrixArr.Items.Count >= 6)
                    {
                        float a = (float)GetNum(_reader.Resolve(matrixArr.Items[0])!);
                        float b = (float)GetNum(_reader.Resolve(matrixArr.Items[1])!);
                        float c = (float)GetNum(_reader.Resolve(matrixArr.Items[2])!);
                        float d = (float)GetNum(_reader.Resolve(matrixArr.Items[3])!);
                        float e = (float)GetNum(_reader.Resolve(matrixArr.Items[4])!);
                        float f = (float)GetNum(_reader.Resolve(matrixArr.Items[5])!);
                        using var formMat = new Matrix(a, b, c, d, e, f);
                        _state.CTM.Multiply(formMat, MatrixOrder.Prepend);
                    }

                    // Clip Form XObject to its BBox transformed into device space
                    var bboxArr = _reader.Resolve(stream.Dictionary.Get("BBox")) as PdfArray;
                    if (bboxArr != null && bboxArr.Items.Count >= 4)
                    {
                        float bx1 = (float)GetNum(_reader.Resolve(bboxArr.Items[0])!);
                        float by1 = (float)GetNum(_reader.Resolve(bboxArr.Items[1])!);
                        float bx2 = (float)GetNum(_reader.Resolve(bboxArr.Items[2])!);
                        float by2 = (float)GetNum(_reader.Resolve(bboxArr.Items[3])!);
                        float rx = Math.Min(bx1, bx2);
                        float ry = Math.Min(by1, by2);
                        float rw = Math.Abs(bx2 - bx1);
                        float rh = Math.Abs(by2 - by1);
                        if (rw <= 0.001f || rh <= 0.001f) return;

                        using var bboxGp = new GraphicsPath();
                        bboxGp.AddRectangle(new RectangleF(rx, ry, rw, rh));
                        bboxGp.Transform(_state.CTM);

                        if (_state.ClipRegion == null)
                            _state.ClipRegion = new Region(bboxGp);
                        else
                            _state.ClipRegion.Intersect(bboxGp);

                        if (IsClipRegionEmpty(_state.ClipRegion)) return;
                    }

                    var formRes = _reader.Resolve(stream.Dictionary.Get("Resources")) as PdfDictionary ?? _resources;
                    var subParser = new PdfContentParser(_reader, formRes, RectangleF.Empty, _recursionDepth + 1, _state.Clone(), _currentVisibility);
                    var subObjects = subParser.Parse(stream.Data);
                    objects.AddRange(subObjects);
                    Warnings.AddRange(subParser.Warnings);
                }
                finally
                {
                    if (_visibilityStack.Count > 0) _currentVisibility = _visibilityStack.Pop();
                    if (_graphicsStack.Count > 0) _state = _graphicsStack.Pop();
                }
            }
            else
            {
                Warnings.Add($"Skipped XObject '{name.Name}' of unknown subtype '{(subtype?.Name ?? "null")}'.");
            }
        }

        private bool HasFilter(PdfDictionary dict, string filterName)
        {
            var filterObj = _reader.Resolve(dict.Get("Filter"));
            if (filterObj is PdfName fn) return fn.Name == filterName;
            if (filterObj is PdfArray fa)
            {
                foreach (var item in fa.Items)
                {
                    if (_reader.Resolve(item) is PdfName sub && sub.Name == filterName) return true;
                }
            }
            return false;
        }

        private void DecodeRawRasterImage(PdfStream stream, int width, int height, LaserImage li)
        {
            var colorSpace = _reader.Resolve(stream.Dictionary.Get("ColorSpace"));
            var bitsPerComponent = _reader.Resolve(stream.Dictionary.Get("BitsPerComponent")) as PdfNumber;
            int bpc = (int)(bitsPerComponent?.IntValue ?? 8);

            string csName = "DeviceRGB";
            if (colorSpace is PdfName n) csName = n.Name;

            if ((csName != "DeviceRGB" && csName != "DeviceGray") || bpc != 8)
            {
                Warnings.Add($"Image Data Present but format not supported for decoding: {csName} {bpc}bpc.");
                return;
            }

            try
            {
                var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                var bmpData = bmp.LockBits(new Rectangle(0, 0, width, height), System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);

                byte[] pixelData = stream.Data;
                int stride = bmpData.Stride;
                IntPtr ptr = bmpData.Scan0;
                int bytesPerPixel = csName == "DeviceRGB" ? 3 : 1;

                if (pixelData.Length < width * height * bytesPerPixel)
                {
                    bmp.UnlockBits(bmpData);
                    bmp.Dispose();
                    Warnings.Add($"Image data length mismatch. Expected {width * height * bytesPerPixel}, got {pixelData.Length}.");
                    return;
                }

                byte[] dstBytes = new byte[height * stride];
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++)
                    {
                        int srcIdx = (y * width + x) * bytesPerPixel;
                        int dstIdx = y * stride + x * 3;

                        byte r = pixelData[srcIdx];
                        byte g = bytesPerPixel == 3 ? pixelData[srcIdx + 1] : r;
                        byte b = bytesPerPixel == 3 ? pixelData[srcIdx + 2] : r;

                        dstBytes[dstIdx] = b;
                        dstBytes[dstIdx + 1] = g;
                        dstBytes[dstIdx + 2] = r;
                    }
                }
                Marshal.Copy(dstBytes, 0, ptr, dstBytes.Length);
                bmp.UnlockBits(bmpData);

                var smaskObj = _reader.Resolve(stream.Dictionary.Get("SMask"));
                var maskObj = _reader.Resolve(stream.Dictionary.Get("Mask"));
                PdfStream? maskStream = smaskObj as PdfStream ?? maskObj as PdfStream;

                if (maskStream != null)
                {
                    System.Drawing.Imaging.BitmapData? mainData = null;
                    System.Drawing.Imaging.BitmapData? resData = null;
                    Bitmap? builder = null;
                    try
                    {
                        int mw = (int)((_reader.Resolve(maskStream.Dictionary.Get("Width")) as PdfNumber)?.IntValue ?? width);
                        int mh = (int)((_reader.Resolve(maskStream.Dictionary.Get("Height")) as PdfNumber)?.IntValue ?? height);
                        if (mw == width && mh == height && maskStream.Data != null && maskStream.Data.Length >= width * height)
                        {
                            builder = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            mainData = bmp.LockBits(new Rectangle(0, 0, width, height), System.Drawing.Imaging.ImageLockMode.ReadOnly, bmp.PixelFormat);
                            var maskData = maskStream.Data;
                            resData = builder.LockBits(new Rectangle(0, 0, width, height), System.Drawing.Imaging.ImageLockMode.WriteOnly, builder.PixelFormat);

                            int srcStride = mainData.Stride;
                            int dstStride = resData.Stride;
                            byte[] srcLine = new byte[srcStride];
                            byte[] dstLine = new byte[dstStride];

                            for (int y = 0; y < height; y++)
                            {
                                Marshal.Copy((IntPtr)(mainData.Scan0.ToInt64() + y * srcStride), srcLine, 0, srcStride);
                                for (int x = 0; x < width; x++)
                                {
                                    byte b = srcLine[x * 3];
                                    byte g = srcLine[x * 3 + 1];
                                    byte r = srcLine[x * 3 + 2];
                                    byte alpha = maskData[y * width + x];

                                    dstLine[x * 4] = b;
                                    dstLine[x * 4 + 1] = g;
                                    dstLine[x * 4 + 2] = r;
                                    dstLine[x * 4 + 3] = alpha;
                                }
                                Marshal.Copy(dstLine, 0, (IntPtr)(resData.Scan0.ToInt64() + y * dstStride), dstLine.Length);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Warnings.Add($"Failed to apply SMask: {ex.Message}");
                        builder?.Dispose();
                        builder = null;
                    }
                    finally
                    {
                        if (mainData != null) bmp.UnlockBits(mainData);
                        if (resData != null && builder != null) builder.UnlockBits(resData);
                    }

                    if (builder != null)
                    {
                        bmp.Dispose();
                        bmp = builder;
                    }
                }

                li.Image = bmp;
            }
            catch (Exception ex)
            {
                Warnings.Add($"Failed to decode bitmap: {ex.Message}");
            }
        }

        private void ProcessExtGState(PdfName name)
        {
            if (_resources == null) return;
            var extGState = _reader.Resolve(_resources.Get("ExtGState")) as PdfDictionary;
            if (extGState == null) return;

            var dictionary = _reader.Resolve(extGState.Get(name.Name)) as PdfDictionary;
            if (dictionary == null) return;

            if (dictionary.ContainsKey("ca"))
            {
                var ca = _reader.Resolve(dictionary.Get("ca")) as PdfNumber;
                if (ca != null) _state.FillAlpha = (float)ca.RealValue;
            }
            if (dictionary.ContainsKey("CA"))
            {
                var CA = _reader.Resolve(dictionary.Get("CA")) as PdfNumber;
                if (CA != null) _state.StrokeAlpha = (float)CA.RealValue;
            }
        }

        private void ProcessBDC(List<PdfObject> operands)
        {
            // Push PREVIOUS visibility before computing child visibility so EMC restores the enclosing state
            _visibilityStack.Push(_currentVisibility);

            if (!_currentVisibility) return; // Already hidden by an enclosing layer

            bool isVisible = true;
            if (operands.Count >= 2)
            {
                if (operands[1] is PdfDictionary props)
                {
                    if (props.ContainsKey("OC"))
                    {
                        var rawOC = props.Get("OC");
                        if (rawOC is PdfReference refObj)
                        {
                            if (!IsOCGVisible(refObj)) isVisible = false;
                        }
                        else
                        {
                            var resolved = _reader.Resolve(rawOC);
                            if (resolved != null && !IsOCGVisible(resolved)) isVisible = false;
                        }
                    }
                }
                else if (operands[0] is PdfName tag && tag.Name == "OC" && operands[1] is PdfName propName)
                {
                    var resProps = _reader.Resolve(_resources.Get("Properties")) as PdfDictionary;
                    if (resProps != null && resProps.ContainsKey(propName.Name))
                    {
                        var rawProp = resProps.Get(propName.Name);
                        if (rawProp is PdfReference refObj)
                        {
                            if (!IsOCGVisible(refObj)) isVisible = false;
                        }
                        else
                        {
                            var resolved = _reader.Resolve(rawProp);
                            if (resolved != null && !IsOCGVisible(resolved)) isVisible = false;
                        }
                    }
                }
            }

            _currentVisibility = isVisible;
        }

        private void UpdateClipBounds()
        {
            if (_currentPath.PointCount == 0)
            {
                _isClipping = false;
                return;
            }

            using var tempPath = (GraphicsPath)_currentPath.Clone();
            tempPath.Transform(_state.CTM);

            if (_state.ClipRegion == null)
            {
                _state.ClipRegion = new Region(tempPath);
            }
            else
            {
                _state.ClipRegion.Intersect(tempPath);
            }
            _isClipping = false;
        }

        private static bool IsClipRegionEmpty(Region region)
        {
            using var bmp = new Bitmap(1, 1);
            using var g = Graphics.FromImage(bmp);
            var bounds = region.GetBounds(g);
            return bounds.Width <= 0.05f || bounds.Height <= 0.05f;
        }

        private static bool IsIgnoredStateOperator(string op)
        {
            return op == "J" || op == "j" || op == "M" || op == "d" || op == "ri" || op == "i" ||
                   op == "DP" || op == "MP" || op == "sh";
        }

        private static double GetNum(PdfObject obj)
        {
            return obj is PdfNumber n ? n.RealValue : 0;
        }

        private void SetColorFromComponents(List<PdfObject> operands, bool stroke, string colorSpace)
        {
            // sc / scn / SC / SCN may have a trailing Pattern PdfName operand; strip non-numeric trailing items
            var nums = operands.Where(o => o is PdfNumber).ToList();
            if (nums.Count == 0) return;

            if (colorSpace == "DeviceGray" || nums.Count == 1)
                SetColor(nums, stroke, "DeviceGray");
            else if (colorSpace == "DeviceRGB" || nums.Count == 3)
                SetColor(nums, stroke, "DeviceRGB");
            else if (colorSpace == "DeviceCMYK" || nums.Count >= 4)
                SetColor(nums, stroke, "DeviceCMYK");
        }

        private void SetColor(List<PdfObject> operands, bool stroke, string space)
        {
            float[] vals = operands.Select(o => (float)GetNum(o)).ToArray();
            Color c = Color.Black;

            if (space == "DeviceGray" && vals.Length >= 1)
            {
                int v = Math.Clamp((int)Math.Round(vals[0] * 255.0), 0, 255);
                c = Color.FromArgb(v, v, v);
            }
            else if (space == "DeviceRGB" && vals.Length >= 3)
            {
                int r = Math.Clamp((int)Math.Round(vals[0] * 255.0), 0, 255);
                int g = Math.Clamp((int)Math.Round(vals[1] * 255.0), 0, 255);
                int b = Math.Clamp((int)Math.Round(vals[2] * 255.0), 0, 255);
                c = Color.FromArgb(r, g, b);
            }
            else if (space == "DeviceCMYK" && vals.Length >= 4)
            {
                float C = vals[0];
                float M = vals[1];
                float Y = vals[2];
                float K = vals[3];
                int r = Math.Clamp((int)Math.Round(255.0 * (1 - C) * (1 - K)), 0, 255);
                int g = Math.Clamp((int)Math.Round(255.0 * (1 - M) * (1 - K)), 0, 255);
                int b = Math.Clamp((int)Math.Round(255.0 * (1 - Y) * (1 - K)), 0, 255);
                c = Color.FromArgb(r, g, b);
            }

            if (stroke)
            {
                _state.StrokeColorSpace = space;
                _state.StrokeColor = c;
            }
            else
            {
                _state.FillColorSpace = space;
                _state.FillColor = c;
            }
        }

        private static bool IsWhite(Color c)
        {
            return c.R > 250 && c.G > 250 && c.B > 250;
        }

        private void EnsureOCPropertiesLoaded()
        {
            if (_ocPropertiesLoaded) return;
            _ocPropertiesLoaded = true;

            var trailer = _reader.Trailer;
            if (trailer == null) return;

            var root = _reader.Resolve(trailer.Get("Root")) as PdfDictionary;
            if (root == null) return;

            var ocProps = _reader.Resolve(root.Get("OCProperties")) as PdfDictionary;
            if (ocProps == null) return;

            var d = _reader.Resolve(ocProps.Get("D")) as PdfDictionary;
            if (d == null) return;

            var baseState = _reader.Resolve(d.Get("BaseState")) as PdfName;
            if (baseState != null && baseState.Name == "OFF") _ocBaseStateOn = false;

            var offArr = _reader.Resolve(d.Get("OFF")) as PdfArray;
            if (offArr != null)
            {
                foreach (var item in offArr.Items)
                {
                    if (item is PdfReference refObj) _ocOffList.Add(refObj);
                }
            }

            var onArr = _reader.Resolve(d.Get("ON")) as PdfArray;
            if (onArr != null)
            {
                foreach (var item in onArr.Items)
                {
                    if (item is PdfReference refObj) _ocOnList.Add(refObj);
                }
            }
        }

        private bool IsOCGVisible(PdfObject ocgOrName)
        {
            EnsureOCPropertiesLoaded();

            if (ocgOrName is PdfReference refObj)
            {
                if (_ocBaseStateOn)
                {
                    if (_ocOffList.Contains(refObj)) return false;

                    // Also check if resolved OCG is actually an OCMD dict, or check /Intent
                    var resolved = _reader.Resolve(refObj);
                    if (resolved is PdfDictionary dict)
                    {
                        var type = _reader.Resolve(dict.Get("Type")) as PdfName;
                        if (type != null && type.Name == "OCMD")
                            return IsOCGVisible(dict);
                    }
                    return true;
                }
                else
                {
                    if (_ocOnList.Contains(refObj)) return true;

                    var resolved = _reader.Resolve(refObj);
                    if (resolved is PdfDictionary dict)
                    {
                        var type = _reader.Resolve(dict.Get("Type")) as PdfName;
                        if (type != null && type.Name == "OCMD")
                            return IsOCGVisible(dict);
                    }
                    return false;
                }
            }
            else if (ocgOrName is PdfDictionary ocmd)
            {
                // Inspect raw /OCGs BEFORE Resolve so single PdfReference stays a PdfReference
                var rawOcgs = ocmd.Get("OCGs");
                var list = new List<PdfReference>();
                if (rawOcgs is PdfReference singleRef)
                {
                    list.Add(singleRef);
                }
                else
                {
                    var resolvedOcgs = _reader.Resolve(rawOcgs);
                    if (resolvedOcgs is PdfReference refItem) list.Add(refItem);
                    else if (resolvedOcgs is PdfArray arr)
                    {
                        foreach (var item in arr.Items)
                        {
                            if (item is PdfReference r) list.Add(r);
                        }
                    }
                }

                if (list.Count == 0) return true;

                var policy = _reader.Resolve(ocmd.Get("P")) as PdfName;
                string pName = policy?.Name ?? "AnyOn";

                return pName switch
                {
                    "AllOn" => list.All(r => IsOCGVisible(r)),
                    "AnyOff" => list.Any(r => !IsOCGVisible(r)),
                    "AllOff" => list.All(r => !IsOCGVisible(r)),
                    _ => list.Any(r => IsOCGVisible(r))
                };
            }

            return true;
        }
    }
}
