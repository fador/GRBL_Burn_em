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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace grbl_burn_em.Data;

[SupportedOSPlatform("windows")]
#pragma warning disable CS8600 // Converting null literal or possible null value to non-nullable type.
#pragma warning disable CS8602 // Dereference of a possibly null reference.
#pragma warning disable CS8604 // Possible null reference argument.
public class SvgImporter
{
    private static readonly Regex FuncRegex = new Regex(@"(\w+)\s*\(([^)]+)\)", RegexOptions.Compiled);
    private static readonly Regex CssCommentRegex = new Regex(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex CssRuleRegex = new Regex(@"([^{}]+)\{([^{}]*)\}", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex ColorRgbaRegex = new Regex(@"^(rgba?|hsla?)\s*\(([^)]+)\)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> NonRenderedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "defs", "clippath", "mask", "pattern", "marker", "symbol",
        "metadata", "title", "desc", "style", "filter",
        "lineargradient", "radialgradient", "script"
    };

    private sealed class SvgCssRule
    {
        public string? Tag { get; init; }
        public string? ClassName { get; init; }
        public string? Id { get; init; }
        public int Specificity { get; init; }
        public int SourceOrder { get; init; }
        public Dictionary<string, (string Value, bool Important)> Declarations { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class SvgStyleContext
    {
        public string Fill { get; set; } = "black";
        public string Stroke { get; set; } = "none";
        public float Opacity { get; set; } = 1.0f; // Effective multiplicative opacity down tree
        public float FillOpacity { get; set; } = 1.0f;
        public float StrokeOpacity { get; set; } = 1.0f;
        public float StrokeWidth { get; set; } = 1.0f;
        public string Visibility { get; set; } = "visible";
        public string FontSize { get; set; } = "12";
        public string FontFamily { get; set; } = "Arial";
        public string FontWeight { get; set; } = "normal";
        public string FontStyle { get; set; } = "normal";
        public string TextAnchor { get; set; } = "start";
        public Region? ClipRegion { get; set; }

        public SvgStyleContext Clone()
        {
            return new SvgStyleContext
            {
                Fill = Fill,
                Stroke = Stroke,
                Opacity = Opacity,
                FillOpacity = FillOpacity,
                StrokeOpacity = StrokeOpacity,
                StrokeWidth = StrokeWidth,
                Visibility = Visibility,
                FontSize = FontSize,
                FontFamily = FontFamily,
                FontWeight = FontWeight,
                FontStyle = FontStyle,
                TextAnchor = TextAnchor,
                ClipRegion = ClipRegion?.Clone()
            };
        }
    }

    private sealed class SvgImportContext
    {
        public XDocument Document { get; init; } = default!;
        public string? BaseDirectory { get; init; }
        public List<SvgCssRule> CssRules { get; init; } = new();
        public Dictionary<string, XElement> IdLookup { get; init; } = new(StringComparer.Ordinal);
        public HashSet<string> ActiveUseIds { get; init; } = new(StringComparer.Ordinal);
    }

    public static List<LaserObject> Import(string filePath)
    {
        var laserObjects = new List<LaserObject>();

        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null
            };
            using var reader = XmlReader.Create(filePath, settings);
            var xml = XDocument.Load(reader);
            var svg = xml.Root;
            if (svg == null || svg.Name.LocalName != "svg") return laserObjects;

            float pxToMm = 25.4f / 96.0f;
            float width = ParseDimension(svg.Attribute("width")?.Value, 0) * pxToMm;
            float height = ParseDimension(svg.Attribute("height")?.Value, 0) * pxToMm;

            var viewBoxAttr = svg.Attribute("viewBox");
            float vx = 0, vy = 0, vw = 0, vh = 0;
            bool hasViewBox = false;

            if (viewBoxAttr != null)
            {
                var parts = ParseNumbers(viewBoxAttr.Value);
                if (parts.Length == 4)
                {
                    vx = parts[0]; vy = parts[1];
                    vw = parts[2]; vh = parts[3];
                    hasViewBox = true;

                    if (width == 0) width = vw;
                    if (height == 0) height = vh;
                }
            }

            if (height == 0) height = 1000;
            if (width == 0) width = (hasViewBox && vw > 0) ? vw : 1000;

            using var globalTransform = new Matrix();

            if (hasViewBox && vw > 0 && vh > 0)
            {
                globalTransform.Translate(-vx, -vy);
                globalTransform.Scale(width / vw, height / vh, MatrixOrder.Append);
            }
            else
            {
                globalTransform.Scale(pxToMm, pxToMm, MatrixOrder.Append);
            }

            // Laser coordinate system flip: Y-Up vs SVG Y-Down
            globalTransform.Scale(1, -1, MatrixOrder.Append);
            globalTransform.Translate(0, height, MatrixOrder.Append);

            var ctx = new SvgImportContext
            {
                Document = xml,
                BaseDirectory = Path.GetDirectoryName(Path.GetFullPath(filePath)),
                CssRules = ParseStylesheets(xml),
                IdLookup = BuildIdLookup(xml)
            };

            var rootStyle = new SvgStyleContext();
            ParseElement(svg, laserObjects, globalTransform, rootStyle, ctx, isRootSvg: true, depth: 0);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Error importing SVG: {ex.Message}");
        }

        return laserObjects;
    }

    private static Dictionary<string, XElement> BuildIdLookup(XDocument doc)
    {
        var map = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var e in doc.Descendants())
        {
            var id = e.Attribute("id")?.Value;
            if (!string.IsNullOrEmpty(id) && !map.ContainsKey(id))
            {
                map[id] = e;
            }
        }
        return map;
    }

    private static List<SvgCssRule> ParseStylesheets(XDocument doc)
    {
        var rules = new List<SvgCssRule>();
        int order = 0;

        foreach (var styleElem in doc.Descendants().Where(e => e.Name.LocalName.Equals("style", StringComparison.OrdinalIgnoreCase)))
        {
            string rawCss = CssCommentRegex.Replace(styleElem.Value ?? string.Empty, string.Empty);
            foreach (Match m in CssRuleRegex.Matches(rawCss))
            {
                string selectorList = m.Groups[1].Value;
                string body = m.Groups[2].Value;
                var decls = ParseStyleDeclarations(body);
                if (decls.Count == 0) continue;

                foreach (var rawSel in selectorList.Split(','))
                {
                    string sel = rawSel.Trim();
                    if (string.IsNullOrEmpty(sel) || sel.StartsWith("@")) continue;

                    // If descendant/child combinators appear, match on the rightmost simple selector
                    var parts = sel.Split(new[] { ' ', '>', '+', '~' }, StringSplitOptions.RemoveEmptyEntries);
                    string simple = parts.Length > 0 ? parts[^1].Trim() : sel;

                    // Strip pseudo-classes like :hover if any
                    int colonIdx = simple.IndexOf(':');
                    if (colonIdx > 0) simple = simple.Substring(0, colonIdx);

                    var rule = ParseSimpleSelector(simple, decls, order++);
                    if (rule != null) rules.Add(rule);
                }
            }
        }
        return rules;
    }

    private static SvgCssRule? ParseSimpleSelector(string sel, Dictionary<string, (string Value, bool Important)> decls, int order)
    {
        if (string.IsNullOrEmpty(sel)) return null;

        string? id = null;
        string? cls = null;
        string? tag = null;
        int ids = 0, classes = 0, tags = 0;

        string work = sel;
        int hashIdx = work.IndexOf('#');
        if (hashIdx >= 0)
        {
            int dotAfterHash = work.IndexOf('.', hashIdx);
            id = dotAfterHash > hashIdx ? work.Substring(hashIdx + 1, dotAfterHash - hashIdx - 1) : work.Substring(hashIdx + 1);
            ids = 1;
            work = work.Remove(hashIdx, (dotAfterHash > hashIdx ? dotAfterHash - hashIdx : work.Length - hashIdx));
        }

        int dotIdx = work.IndexOf('.');
        if (dotIdx >= 0)
        {
            cls = work.Substring(dotIdx + 1);
            classes = 1;
            work = work.Substring(0, dotIdx);
        }

        if (!string.IsNullOrEmpty(work) && work != "*")
        {
            tag = work;
            tags = 1;
        }

        if (id == null && cls == null && tag == null && work != "*")
            return null;

        return new SvgCssRule
        {
            Tag = tag,
            ClassName = cls,
            Id = id,
            Specificity = ids * 10000 + classes * 100 + tags,
            SourceOrder = order,
            Declarations = decls
        };
    }

    private static Dictionary<string, (string Value, bool Important)> ParseStyleDeclarations(string? styleStr)
    {
        var dict = new Dictionary<string, (string Value, bool Important)>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(styleStr)) return dict;

        foreach (var part in styleStr.Split(';'))
        {
            int colon = part.IndexOf(':');
            if (colon <= 0) continue;

            string key = part.Substring(0, colon).Trim();
            string val = part.Substring(colon + 1).Trim();
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(val)) continue;

            bool important = false;
            if (val.EndsWith("!important", StringComparison.OrdinalIgnoreCase))
            {
                important = true;
                val = val.Substring(0, val.Length - "!important".Length).Trim();
            }

            if (!dict.TryGetValue(key, out var existing) || important || !existing.Important)
            {
                dict[key] = (val, important);
            }
        }
        return dict;
    }

    private static Dictionary<string, string> ResolveElementProperties(XElement elem, SvgImportContext ctx)
    {
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var importantProps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Lowest priority: Presentation XML attributes
        foreach (var attr in elem.Attributes())
        {
            string attrName = attr.Name.LocalName;
            if (!attrName.Equals("style", StringComparison.OrdinalIgnoreCase) &&
                !attrName.Equals("transform", StringComparison.OrdinalIgnoreCase))
            {
                props[attrName] = attr.Value.Trim();
            }
        }

        // 2. Medium priority: Matching <style> CSS rules (sorted by specificity ascending, then sourceOrder ascending)
        if (ctx.CssRules.Count > 0)
        {
            string elemTag = elem.Name.LocalName;
            string? elemId = elem.Attribute("id")?.Value;
            string? classAttr = elem.Attribute("class")?.Value;
            HashSet<string>? elemClasses = null;
            if (!string.IsNullOrWhiteSpace(classAttr))
            {
                elemClasses = new HashSet<string>(
                    classAttr.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries),
                    StringComparer.Ordinal);
            }

            var matched = ctx.CssRules
                .Where(r =>
                    (r.Tag == null || r.Tag.Equals(elemTag, StringComparison.OrdinalIgnoreCase)) &&
                    (r.Id == null || (!string.IsNullOrEmpty(elemId) && r.Id.Equals(elemId, StringComparison.Ordinal))) &&
                    (r.ClassName == null || (elemClasses != null && elemClasses.Contains(r.ClassName))))
                .OrderBy(r => r.Specificity)
                .ThenBy(r => r.SourceOrder);

            foreach (var rule in matched)
            {
                foreach (var kvp in rule.Declarations)
                {
                    if (kvp.Value.Important || !importantProps.Contains(kvp.Key))
                    {
                        props[kvp.Key] = kvp.Value.Value;
                        if (kvp.Value.Important) importantProps.Add(kvp.Key);
                    }
                }
            }
        }

        // 3. Highest priority: Inline style="..."
        var inlineDecls = ParseStyleDeclarations(elem.Attribute("style")?.Value);
        foreach (var kvp in inlineDecls)
        {
            if (kvp.Value.Important || !importantProps.Contains(kvp.Key))
            {
                props[kvp.Key] = kvp.Value.Value;
                if (kvp.Value.Important) importantProps.Add(kvp.Key);
            }
        }

        return props;
    }

    private static SvgStyleContext BuildChildStyle(
        XElement elem,
        SvgStyleContext parent,
        Dictionary<string, string> resolvedProps,
        Matrix worldTransform,
        SvgImportContext ctx,
        out bool displayNone,
        out bool clipEmpty)
    {
        displayNone = resolvedProps.TryGetValue("display", out var disp) &&
                      disp.Equals("none", StringComparison.OrdinalIgnoreCase);
        clipEmpty = false;

        var style = parent.Clone();

        // Inheritable properties override parent if explicitly set (and != "inherit")
        if (resolvedProps.TryGetValue("fill", out var fill) && !fill.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            style.Fill = fill;

        if (resolvedProps.TryGetValue("stroke", out var stroke) && !stroke.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            style.Stroke = stroke;

        if (resolvedProps.TryGetValue("fill-opacity", out var fo) && !fo.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            style.FillOpacity = ParseOpacity(fo, style.FillOpacity);

        if (resolvedProps.TryGetValue("stroke-opacity", out var so) && !so.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            style.StrokeOpacity = ParseOpacity(so, style.StrokeOpacity);

        if (resolvedProps.TryGetValue("stroke-width", out var sw) && !sw.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            style.StrokeWidth = Math.Max(0f, ParseDimension(sw, style.StrokeWidth));

        if (resolvedProps.TryGetValue("visibility", out var vis) && !vis.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            style.Visibility = vis.ToLowerInvariant();

        if (resolvedProps.TryGetValue("font-size", out var fs) && !fs.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            style.FontSize = fs;

        if (resolvedProps.TryGetValue("font-family", out var ff) && !ff.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            style.FontFamily = ff;

        if (resolvedProps.TryGetValue("font-weight", out var fw) && !fw.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            style.FontWeight = fw;

        if (resolvedProps.TryGetValue("font-style", out var fst) && !fst.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            style.FontStyle = fst;

        if (resolvedProps.TryGetValue("text-anchor", out var ta) && !ta.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            style.TextAnchor = ta;

        // Opacity multiplies down the render tree (not reset on child)
        if (resolvedProps.TryGetValue("opacity", out var op) && !op.Equals("inherit", StringComparison.OrdinalIgnoreCase))
        {
            style.Opacity = Math.Clamp(style.Opacity * ParseOpacity(op, 1.0f), 0f, 1f);
        }

        // Handle clip-path="url(#id)"
        if (resolvedProps.TryGetValue("clip-path", out var clipAttr) &&
            !clipAttr.Equals("none", StringComparison.OrdinalIgnoreCase) &&
            !clipAttr.Equals("inherit", StringComparison.OrdinalIgnoreCase))
        {
            var clipGp = BuildClipPathGeometry(clipAttr, worldTransform, ctx);
            if (clipGp == null)
            {
                clipEmpty = true;
            }
            else
            {
                using (clipGp)
                {
                    var cb = clipGp.GetBounds();
                    if (cb.Width <= 0.0005f || cb.Height <= 0.0005f)
                    {
                        clipEmpty = true;
                    }
                    else
                    {
                        if (style.ClipRegion == null)
                            style.ClipRegion = new Region(clipGp);
                        else
                            style.ClipRegion.Intersect(clipGp);
                    }
                }
            }
        }

        return style;
    }

    private static GraphicsPath? BuildClipPathGeometry(string clipAttr, Matrix worldTransform, SvgImportContext ctx)
    {
        int hashIdx = clipAttr.IndexOf('#');
        if (hashIdx < 0) return null;

        int endIdx = clipAttr.IndexOf(')', hashIdx);
        string id = (endIdx > hashIdx ? clipAttr.Substring(hashIdx + 1, endIdx - hashIdx - 1) : clipAttr.Substring(hashIdx + 1))
            .Trim('"', '\'', ' ');

        if (!ctx.IdLookup.TryGetValue(id, out var clipElem))
            return null;

        using var clipMat = worldTransform.Clone();
        var clipTransformAttr = clipElem.Attribute("transform")?.Value;
        if (!string.IsNullOrWhiteSpace(clipTransformAttr))
        {
            using var lm = ParseTransform(clipTransformAttr);
            clipMat.Multiply(lm);
        }

        var combined = new GraphicsPath();
        foreach (var child in clipElem.Elements())
        {
            using var childMat = clipMat.Clone();
            var childT = child.Attribute("transform")?.Value;
            if (!string.IsNullOrWhiteSpace(childT))
            {
                using var lm = ParseTransform(childT);
                childMat.Multiply(lm);
            }

            using var childGp = BuildShapeGraphicsPath(child);
            if (childGp != null && childGp.PointCount > 0)
            {
                childGp.Transform(childMat);
                combined.AddPath(childGp, false);
            }
        }

        if (combined.PointCount == 0)
        {
            combined.Dispose();
            return null;
        }
        return combined;
    }

    private static float ParseOpacity(string? val, float def)
    {
        if (string.IsNullOrWhiteSpace(val)) return def;
        string t = val.Trim();
        if (t.EndsWith("%"))
        {
            if (float.TryParse(t.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out float pct))
                return Math.Clamp(pct / 100f, 0f, 1f);
            return def;
        }
        if (float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
            return Math.Clamp(v, 0f, 1f);
        return def;
    }

    private static bool IsPaintTransparent(string? paint)
    {
        if (string.IsNullOrWhiteSpace(paint)) return false;
        string p = paint.Trim().ToLowerInvariant();
        if (p == "none" || p == "transparent") return true;

        // 8-digit hex #rrggbbaa or 4-digit #rgba
        if (p.StartsWith("#"))
        {
            if (p.Length == 9 && int.TryParse(p.Substring(7, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int a8))
                return a8 <= 1;
            if (p.Length == 5 && int.TryParse(p.Substring(4, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int a4))
                return a4 == 0;
            return false;
        }

        var m = ColorRgbaRegex.Match(p);
        if (m.Success)
        {
            var args = m.Groups[2].Value.Split(new[] { ',', ' ', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if ((m.Groups[1].Value.Equals("rgba", StringComparison.OrdinalIgnoreCase) ||
                 m.Groups[1].Value.Equals("hsla", StringComparison.OrdinalIgnoreCase) ||
                 args.Length == 4) && args.Length >= 4)
            {
                float alpha = ParseOpacity(args[3], 1f);
                return alpha <= 0.001f;
            }
        }
        return false;
    }

    private static bool HasVisiblePaint(SvgStyleContext style)
    {
        if (style.Opacity <= 0.001f) return false;

        bool hasFill = !IsPaintTransparent(style.Fill) && (style.FillOpacity * style.Opacity) > 0.001f;
        bool hasStroke = !IsPaintTransparent(style.Stroke) &&
                         (style.StrokeOpacity * style.Opacity) > 0.001f &&
                         style.StrokeWidth > 0f;

        return hasFill || hasStroke;
    }

    private static bool IsElementClippedOut(Region? clipRegion, RectangleF bounds)
    {
        if (clipRegion == null) return false;
        // Inflate slightly so exact 0-width / 0-height lines (horizontal/vertical segments) still hit-test against Region
        var testRect = bounds;
        if (testRect.Width < 0.01f) testRect.Inflate(0.01f, 0f);
        if (testRect.Height < 0.01f) testRect.Inflate(0f, 0.01f);
        return !clipRegion.IsVisible(testRect);
    }

    private static void ParseElement(
        XElement elem,
        List<LaserObject> list,
        Matrix parentTransform,
        SvgStyleContext parentStyle,
        SvgImportContext ctx,
        bool isRootSvg = false,
        bool allowTemplateContainer = false,
        int depth = 0)
    {
        if (depth > 32) return;

        string name = elem.Name.LocalName.ToLowerInvariant();

        // Skip non-rendered container definitions unless instantiated via <use>
        if (!allowTemplateContainer && NonRenderedTags.Contains(name))
            return;

        using var currentTransform = parentTransform.Clone();
        var transformAttr = elem.Attribute("transform");
        if (transformAttr != null)
        {
            using var localMat = ParseTransform(transformAttr.Value);
            currentTransform.Multiply(localMat);
        }

        // Nested <svg> establishes x/y translation and viewBox scaling
        if (name == "svg" && !isRootSvg)
        {
            float sx = ParseDimension(elem.Attribute("x")?.Value, 0);
            float sy = ParseDimension(elem.Attribute("y")?.Value, 0);
            if (sx != 0 || sy != 0) currentTransform.Translate(sx, sy);

            var vbAttr = elem.Attribute("viewBox");
            if (vbAttr != null)
            {
                var parts = ParseNumbers(vbAttr.Value);
                if (parts.Length == 4 && parts[2] > 0 && parts[3] > 0)
                {
                    float nw = ParseDimension(elem.Attribute("width")?.Value, parts[2]);
                    float nh = ParseDimension(elem.Attribute("height")?.Value, parts[3]);
                    currentTransform.Scale(nw / parts[2], nh / parts[3]);
                    currentTransform.Translate(-parts[0], -parts[1]);
                }
            }
        }

        var props = ResolveElementProperties(elem, ctx);
        var style = BuildChildStyle(elem, parentStyle, props, currentTransform, ctx, out bool displayNone, out bool clipEmpty);

        try
        {
            // display="none", opacity==0, or empty clip-path hides the entire subtree unconditionally
            if (displayNone || style.Opacity <= 0.001f || clipEmpty)
                return;

            bool elementVisible = style.Visibility != "hidden" && style.Visibility != "collapse";

            switch (name)
            {
                case "g":
                case "svg":
                case "a":
                case "symbol":
                    foreach (var child in elem.Elements())
                    {
                        ParseElement(child, list, currentTransform, style, ctx, isRootSvg: false, allowTemplateContainer: false, depth: depth + 1);
                    }
                    break;

                case "use":
                    if (elementVisible)
                        ParseUse(elem, list, currentTransform, style, ctx, depth);
                    break;

                case "path":
                    if (elementVisible) ParsePath(elem, list, currentTransform, style);
                    break;

                case "rect":
                    if (elementVisible) ParseRect(elem, list, currentTransform, style);
                    break;

                case "circle":
                    if (elementVisible) ParseCircle(elem, list, currentTransform, style);
                    break;

                case "ellipse":
                    if (elementVisible) ParseEllipse(elem, list, currentTransform, style);
                    break;

                case "line":
                    if (elementVisible) ParseLine(elem, list, currentTransform, style);
                    break;

                case "polyline":
                    if (elementVisible) ParsePolyline(elem, list, currentTransform, style, false);
                    break;

                case "polygon":
                    if (elementVisible) ParsePolyline(elem, list, currentTransform, style, true);
                    break;

                case "image":
                    if (elementVisible) ParseImage(elem, list, currentTransform, style, ctx);
                    break;

                case "text":
                    if (elementVisible) ParseText(elem, list, currentTransform, style, ctx);
                    break;
            }
        }
        finally
        {
            style.ClipRegion?.Dispose();
        }
    }

    private static void ParseUse(
        XElement useElem,
        List<LaserObject> list,
        Matrix currentTransform,
        SvgStyleContext style,
        SvgImportContext ctx,
        int depth)
    {
        if (depth >= 16) return;

        string? href = useElem.Attribute("href")?.Value ??
                       useElem.Attribute(XNamespace.Get("http://www.w3.org/1999/xlink") + "href")?.Value;
        if (string.IsNullOrWhiteSpace(href)) return;

        string targetId = href.StartsWith("#") ? href.Substring(1) : href;
        if (!ctx.IdLookup.TryGetValue(targetId, out var target)) return;
        if (!ctx.ActiveUseIds.Add(targetId)) return; // Prevent cyclic <use>

        try
        {
            float ux = ParseDimension(useElem.Attribute("x")?.Value, 0);
            float uy = ParseDimension(useElem.Attribute("y")?.Value, 0);

            using var useMat = currentTransform.Clone();
            if (ux != 0 || uy != 0) useMat.Translate(ux, uy);

            if (target.Name.LocalName.Equals("symbol", StringComparison.OrdinalIgnoreCase))
            {
                var vbAttr = target.Attribute("viewBox");
                if (vbAttr != null)
                {
                    var parts = ParseNumbers(vbAttr.Value);
                    if (parts.Length == 4 && parts[2] > 0 && parts[3] > 0)
                    {
                        float uw = ParseDimension(useElem.Attribute("width")?.Value, parts[2]);
                        float uh = ParseDimension(useElem.Attribute("height")?.Value, parts[3]);
                        useMat.Scale(uw / parts[2], uh / parts[3]);
                        useMat.Translate(-parts[0], -parts[1]);
                    }
                }
            }

            ParseElement(target, list, useMat, style, ctx, isRootSvg: false, allowTemplateContainer: true, depth: depth + 1);
        }
        finally
        {
            ctx.ActiveUseIds.Remove(targetId);
        }
    }

    private static GraphicsPath? BuildShapeGraphicsPath(XElement elem)
    {
        string name = elem.Name.LocalName.ToLowerInvariant();
        switch (name)
        {
            case "path":
            {
                var d = elem.Attribute("d")?.Value;
                if (string.IsNullOrWhiteSpace(d)) return null;
                return ParsePathData(d);
            }
            case "rect":
            {
                float x = ParseDimension(elem.Attribute("x")?.Value, 0);
                float y = ParseDimension(elem.Attribute("y")?.Value, 0);
                float w = ParseDimension(elem.Attribute("width")?.Value, 0);
                float h = ParseDimension(elem.Attribute("height")?.Value, 0);
                if (w <= 0 || h <= 0) return null;
                float? rxRaw = elem.Attribute("rx") != null ? ParseDimension(elem.Attribute("rx")!.Value, 0) : null;
                float? ryRaw = elem.Attribute("ry") != null ? ParseDimension(elem.Attribute("ry")!.Value, 0) : null;
                return CreateRoundedRectPath(x, y, w, h, rxRaw, ryRaw);
            }
            case "circle":
            {
                float cx = ParseDimension(elem.Attribute("cx")?.Value, 0);
                float cy = ParseDimension(elem.Attribute("cy")?.Value, 0);
                float r = ParseDimension(elem.Attribute("r")?.Value, 0);
                if (r <= 0) return null;
                var gp = new GraphicsPath();
                gp.AddEllipse(cx - r, cy - r, r * 2, r * 2);
                return gp;
            }
            case "ellipse":
            {
                float cx = ParseDimension(elem.Attribute("cx")?.Value, 0);
                float cy = ParseDimension(elem.Attribute("cy")?.Value, 0);
                float rx = ParseDimension(elem.Attribute("rx")?.Value, 0);
                float ry = ParseDimension(elem.Attribute("ry")?.Value, 0);
                if (rx <= 0 || ry <= 0) return null;
                var gp = new GraphicsPath();
                gp.AddEllipse(cx - rx, cy - ry, rx * 2, ry * 2);
                return gp;
            }
            case "polygon":
            case "polyline":
            {
                var nums = ParseNumbers(elem.Attribute("points")?.Value ?? "");
                if (nums.Length < 4) return null;
                var pts = new PointF[nums.Length / 2];
                for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(nums[i * 2], nums[i * 2 + 1]);
                var gp = new GraphicsPath();
                if (name == "polygon") gp.AddPolygon(pts);
                else gp.AddLines(pts);
                return gp;
            }
            default:
                return null;
        }
    }

    private static GraphicsPath CreateRoundedRectPath(float x, float y, float w, float h, float? rxAttr, float? ryAttr)
    {
        var gp = new GraphicsPath();
        float rx = rxAttr ?? (ryAttr ?? 0f);
        float ry = ryAttr ?? (rxAttr ?? 0f);
        rx = Math.Clamp(rx, 0f, w / 2f);
        ry = Math.Clamp(ry, 0f, h / 2f);

        if (rx <= 1e-4f || ry <= 1e-4f)
        {
            gp.AddRectangle(new RectangleF(x, y, w, h));
            return gp;
        }

        float dx = rx * 2f;
        float dy = ry * 2f;
        gp.StartFigure();
        gp.AddLine(x + rx, y, x + w - rx, y);
        gp.AddArc(x + w - dx, y, dx, dy, 270, 90);
        gp.AddLine(x + w, y + ry, x + w, y + h - ry);
        gp.AddArc(x + w - dx, y + h - dy, dx, dy, 0, 90);
        gp.AddLine(x + w - rx, y + h, x + rx, y + h);
        gp.AddArc(x, y + h - dy, dx, dy, 90, 90);
        gp.AddLine(x, y + h - ry, x, y + ry);
        gp.AddArc(x, y, dx, dy, 180, 90);
        gp.CloseFigure();
        return gp;
    }

    private static void ParsePath(XElement elem, List<LaserObject> list, Matrix transform, SvgStyleContext style)
    {
        if (!HasVisiblePaint(style)) return;

        var d = elem.Attribute("d")?.Value;
        if (string.IsNullOrWhiteSpace(d)) return;

        using var gp = ParsePathData(d);
        AddGraphicsPath(gp, elem, list, transform, style);
    }

    private static void ParseRect(XElement elem, List<LaserObject> list, Matrix transform, SvgStyleContext style)
    {
        if (!HasVisiblePaint(style)) return;

        float x = ParseDimension(elem.Attribute("x")?.Value, 0);
        float y = ParseDimension(elem.Attribute("y")?.Value, 0);
        float w = ParseDimension(elem.Attribute("width")?.Value, 0);
        float h = ParseDimension(elem.Attribute("height")?.Value, 0);
        if (w <= 0 || h <= 0) return;

        float? rx = elem.Attribute("rx") != null ? ParseDimension(elem.Attribute("rx")!.Value, 0) : null;
        float? ry = elem.Attribute("ry") != null ? ParseDimension(elem.Attribute("ry")!.Value, 0) : null;

        using var gp = CreateRoundedRectPath(x, y, w, h, rx, ry);
        AddGraphicsPath(gp, elem, list, transform, style);
    }

    private static void ParseCircle(XElement elem, List<LaserObject> list, Matrix transform, SvgStyleContext style)
    {
        if (!HasVisiblePaint(style)) return;

        float cx = ParseDimension(elem.Attribute("cx")?.Value, 0);
        float cy = ParseDimension(elem.Attribute("cy")?.Value, 0);
        float r = ParseDimension(elem.Attribute("r")?.Value, 0);

        if (r <= 0) return;

        using var gp = new GraphicsPath();
        gp.AddEllipse(cx - r, cy - r, r * 2, r * 2);

        AddGraphicsPath(gp, elem, list, transform, style);
    }

    private static void ParseEllipse(XElement elem, List<LaserObject> list, Matrix transform, SvgStyleContext style)
    {
        if (!HasVisiblePaint(style)) return;

        float cx = ParseDimension(elem.Attribute("cx")?.Value, 0);
        float cy = ParseDimension(elem.Attribute("cy")?.Value, 0);
        float rx = ParseDimension(elem.Attribute("rx")?.Value, 0);
        float ry = ParseDimension(elem.Attribute("ry")?.Value, 0);

        if (rx <= 0 || ry <= 0) return;

        using var gp = new GraphicsPath();
        gp.AddEllipse(cx - rx, cy - ry, rx * 2, ry * 2);

        AddGraphicsPath(gp, elem, list, transform, style);
    }

    private static void ParseLine(XElement elem, List<LaserObject> list, Matrix transform, SvgStyleContext style)
    {
        if (!HasVisiblePaint(style)) return;

        float x1 = ParseDimension(elem.Attribute("x1")?.Value, 0);
        float y1 = ParseDimension(elem.Attribute("y1")?.Value, 0);
        float x2 = ParseDimension(elem.Attribute("x2")?.Value, 0);
        float y2 = ParseDimension(elem.Attribute("y2")?.Value, 0);

        using var gp = new GraphicsPath();
        gp.AddLine(x1, y1, x2, y2);

        AddGraphicsPath(gp, elem, list, transform, style);
    }

    private static void ParsePolyline(XElement elem, List<LaserObject> list, Matrix transform, SvgStyleContext style, bool closed)
    {
        if (!HasVisiblePaint(style)) return;

        var pointsAttr = elem.Attribute("points")?.Value;
        if (string.IsNullOrWhiteSpace(pointsAttr)) return;

        var nums = ParseNumbers(pointsAttr);
        if (nums.Length < 4) return;

        var points = new PointF[nums.Length / 2];
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = new PointF(nums[i * 2], nums[i * 2 + 1]);
        }

        using var gp = new GraphicsPath();
        if (closed)
            gp.AddPolygon(points);
        else
            gp.AddLines(points);

        AddGraphicsPath(gp, elem, list, transform, style);
    }

    private static void ParseImage(XElement elem, List<LaserObject> list, Matrix transform, SvgStyleContext style, SvgImportContext ctx)
    {
        if (style.Opacity <= 0.001f) return;

        var href = elem.Attribute(XNamespace.Get("http://www.w3.org/1999/xlink") + "href")?.Value
                  ?? elem.Attribute("href")?.Value;

        if (string.IsNullOrEmpty(href)) return;

        float x = ParseDimension(elem.Attribute("x")?.Value, 0);
        float y = ParseDimension(elem.Attribute("y")?.Value, 0);
        float w = ParseDimension(elem.Attribute("width")?.Value, 0);
        float h = ParseDimension(elem.Attribute("height")?.Value, 0);
        if (w <= 0 || h <= 0) return;

        Bitmap? bitmap = null;
        try
        {
            if (href.StartsWith("data:image", StringComparison.OrdinalIgnoreCase))
            {
                var idx = href.IndexOf(',');
                if (idx > 0)
                {
                    var base64 = href.Substring(idx + 1);
                    var bytes = Convert.FromBase64String(base64);
                    using var ms = new MemoryStream(bytes);
                    bitmap = new Bitmap(ms);
                }
            }
            else
            {
                string candidatePath = href;
                if (!Path.IsPathRooted(candidatePath) && !string.IsNullOrEmpty(ctx.BaseDirectory))
                {
                    string combined = Path.Combine(ctx.BaseDirectory, candidatePath);
                    if (File.Exists(combined)) candidatePath = combined;
                }
                if (File.Exists(candidatePath))
                {
                    bitmap = new Bitmap(candidatePath);
                }
            }

            if (bitmap != null)
            {
                using (bitmap)
                {
                    var pts = new PointF[] { new PointF(x, y) };
                    transform.TransformPoints(pts);

                    float scaleX = (float)Math.Sqrt(transform.Elements[0] * transform.Elements[0] + transform.Elements[1] * transform.Elements[1]);
                    float scaleY = (float)Math.Sqrt(transform.Elements[2] * transform.Elements[2] + transform.Elements[3] * transform.Elements[3]);
                    if (scaleY <= 0) scaleY = scaleX;

                    var size = new SizeF(w * scaleX, h * scaleY);
                    var pos = new PointF(pts[0].X, pts[0].Y - size.Height);
                    if (IsElementClippedOut(style.ClipRegion, new RectangleF(pos, size)))
                        return;

                    var lImg = new LaserImage
                    {
                        Name = elem.Attribute("id")?.Value ?? "Image",
                        Image = new Bitmap(bitmap),
                        Size = size,
                        Position = pos
                    };
                    list.Add(lImg);
                }
            }
        }
        catch { }
    }

    private static void ParseText(XElement elem, List<LaserObject> list, Matrix transform, SvgStyleContext style, SvgImportContext ctx)
    {
        if (!HasVisiblePaint(style)) return;

        var textPath = elem.Elements().FirstOrDefault(e => e.Name.LocalName == "textPath");
        if (textPath != null)
        {
            ParseTextPath(elem, textPath, list, transform, style, ctx);
            return;
        }

        var txt = elem.Value?.Trim();
        if (string.IsNullOrEmpty(txt))
        {
            var tspan = elem.Element(XNamespace.Get("http://www.w3.org/2000/svg") + "tspan");
            if (tspan != null) txt = tspan.Value?.Trim();
        }

        if (string.IsNullOrEmpty(txt)) return;

        float x = ParseDimension(elem.Attribute("x")?.Value, 0);
        float y = ParseDimension(elem.Attribute("y")?.Value, 0);
        float fontSize = ParseDimension(style.FontSize, 12);
        string fontFamily = ValidateFont(style.FontFamily);
        string textAnchor = style.TextAnchor.ToLowerInvariant();

        var lText = new LaserText()
        {
            Name = elem.Attribute("id")?.Value ?? "Text",
            Text = txt,
            FontSize = fontSize,
            FontName = fontFamily,
            FontStyle = ParseFontStyle(style)
        };

        if (textAnchor == "middle") lText.Anchor = TextAnchor.Middle;
        else if (textAnchor == "end") lText.Anchor = TextAnchor.End;
        else lText.Anchor = TextAnchor.Start;

        float rotation = (float)(Math.Atan2(transform.Elements[1], transform.Elements[0]) * 180 / Math.PI);
        float scale = (float)Math.Sqrt(transform.Elements[0] * transform.Elements[0] + transform.Elements[1] * transform.Elements[1]);

        lText.Rotation = rotation;
        lText.FontSize *= scale;

        var pts = new PointF[] { new PointF(x, y) };
        transform.TransformPoints(pts);
        lText.Position = pts[0];

        lText.UpdateTextSize();
        if (IsElementClippedOut(style.ClipRegion, new RectangleF(lText.Position, lText.Size)))
            return;

        list.Add(lText);
    }

    private static void ParseTextPath(
        XElement textElem,
        XElement textPathElem,
        List<LaserObject> list,
        Matrix transform,
        SvgStyleContext style,
        SvgImportContext ctx)
    {
        string pathData = textPathElem.Attribute("d")?.Value ?? textPathElem.Attribute("path")?.Value;
        using var refTransform = new Matrix();

        if (string.IsNullOrEmpty(pathData))
        {
            string href = textPathElem.Attribute("href")?.Value ??
                          textPathElem.Attribute(XNamespace.Get("http://www.w3.org/1999/xlink") + "href")?.Value;

            if (!string.IsNullOrEmpty(href))
            {
                if (href!.StartsWith("#")) href = href.Substring(1);
                ctx.IdLookup.TryGetValue(href, out var pathElem);
                pathElem ??= GetElementById(textElem.Document, href);
                if (pathElem != null)
                {
                    pathData = pathElem.Attribute("d")?.Value;

                    var tStr = pathElem.Attribute("transform")?.Value;
                    if (!string.IsNullOrEmpty(tStr))
                    {
                        using var t = ParseTransform(tStr!);
                        refTransform.Multiply(t);
                    }
                }
            }
        }

        if (string.IsNullOrEmpty(pathData)) return;

        var backbonePath = new LaserPath();
        backbonePath.Name = (textElem.Attribute("id")?.Value ?? "TextPath") + "_Backbone";
        backbonePath.IsEnabled = false;
        backbonePath.LayerId = Guid.Empty;

        using (var gp = ParsePathData(pathData!))
        {
            if (!refTransform.IsIdentity)
            {
                gp.Transform(refTransform);
            }

            gp.Transform(transform);

            gp.Flatten(null, AppConfiguration.Instance.SvgCurveQuality);
            if (gp.PointCount == 0) return;
            backbonePath.Points = new List<PointF>(gp.PathPoints);
            backbonePath.UpdateBounds();
        }

        List<PointF> backbonePoints = backbonePath.Points;

        string xmlSpace = textElem.Attribute(XNamespace.Xml + "space")?.Value ??
                          textPathElem.Attribute(XNamespace.Xml + "space")?.Value ??
                          "default";

        string rawTxt = textPathElem.Value ?? "";
        string txt = xmlSpace == "preserve"
            ? rawTxt
            : Regex.Replace(rawTxt, @"\s+", " ").Trim();

        if (string.IsNullOrEmpty(txt)) return;

        float fontSize = ParseDimension(style.FontSize, 12);
        float scaleFactor = (float)Math.Sqrt(transform.Elements[0] * transform.Elements[0] + transform.Elements[1] * transform.Elements[1]);
        if (scaleFactor > 0.0001f) fontSize *= scaleFactor;
        string fontFamily = ValidateFont(style.FontFamily);

        FontFamily ffmTmp;
        try { ffmTmp = new FontFamily(fontFamily); } catch { ffmTmp = new FontFamily(FontFamily.GenericSansSerif.Name); }
        using var ffm = ffmTmp;

        var lText = new LaserText()
        {
            Name = textElem.Attribute("id")?.Value ?? "TextPathObj",
            Text = txt,
            FontSize = fontSize,
            FontName = fontFamily,
            FontStyle = ParseFontStyle(style),
            PathId = backbonePath.Id,
            IsEnabled = true
        };

        string textAnchor = style.TextAnchor.ToLowerInvariant();
        if (textAnchor == "middle") lText.Anchor = TextAnchor.Middle;
        else if (textAnchor == "end") lText.Anchor = TextAnchor.End;
        else lText.Anchor = TextAnchor.Start;

        string? startOffsetStr = textPathElem.Attribute("startOffset")?.Value;
        if (!string.IsNullOrEmpty(startOffsetStr))
        {
            if (startOffsetStr.EndsWith("%"))
            {
                if (float.TryParse(startOffsetStr.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out float pctVal))
                {
                    float pct = pctVal / 100f;
                    float totalLen = 0;
                    for (int i = 0; i < backbonePath.Points.Count - 1; i++)
                        totalLen += (float)Math.Sqrt(Math.Pow(backbonePath.Points[i + 1].X - backbonePath.Points[i].X, 2) + Math.Pow(backbonePath.Points[i + 1].Y - backbonePath.Points[i].Y, 2));
                    lText.PathOffset = totalLen * pct;
                }
            }
            else
            {
                lText.PathOffset = ParseDimension(startOffsetStr, 0);
            }
        }

        string side = textPathElem.Attribute("side")?.Value?.ToLower() ?? "left";
        if (side == "right")
        {
            lText.ReversePath = true;
        }

        string method = textPathElem.Attribute("method")?.Value?.ToLower() ?? "align";
        if (method == "stretch") lText.WarpMethod = TextWarpMethod.Stretch;
        else lText.WarpMethod = TextWarpMethod.Align;

        using var tempTextGp = new GraphicsPath();
        var sf = StringFormat.GenericTypographic;
        tempTextGp.AddString(txt, ffm, (int)lText.FontStyle, fontSize, new PointF(0, 0), sf);

        float emHeight = ffm.GetEmHeight(lText.FontStyle);
        float cellAscent = ffm.GetCellAscent(lText.FontStyle);
        float baselineY = (fontSize * cellAscent) / emHeight;

        using var mat = new Matrix();
        mat.Translate(0, -baselineY);
        tempTextGp.Transform(mat);

        RectangleF finalBounds;

        var effectiveBackbone = new List<PointF>(backbonePoints);
        if (lText.ReversePath)
        {
            effectiveBackbone.Reverse();
        }

        if (lText.WarpMethod == TextWarpMethod.Stretch)
        {
            using var warpedGp = PathWarp.CreateWarpedPath(tempTextGp, effectiveBackbone, lText.PathOffset);
            finalBounds = warpedGp.GetBounds();
        }
        else
        {
            PathWarp.ComputeBackboneProperties(effectiveBackbone, out var lengths, out var normals);
            float totalPathLen = lengths.Last();

            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            bool hasPoints = false;

            using (var tmpBmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(tmpBmp))
            using (var f = new Font(ffm, fontSize, lText.FontStyle, GraphicsUnit.World))
            {
                float totalWidth = 0;
                var charAdvances = new List<float>();
                foreach (char ch in txt)
                {
                    if (char.IsControl(ch))
                    {
                        charAdvances.Add(0);
                        continue;
                    }
                    string s = ch.ToString();
                    float adv = g.MeasureString(s, f, 1000, sf).Width;
                    if (adv <= 0) adv = fontSize * 0.3f;
                    charAdvances.Add(adv);
                    totalWidth += adv;
                }

                float curX = 0;
                if (lText.Anchor == TextAnchor.Middle) curX = -totalWidth / 2f;
                else if (lText.Anchor == TextAnchor.End) curX = -totalWidth;

                int charIndex = 0;
                foreach (char ch in txt)
                {
                    float advance = charAdvances[charIndex++];
                    if (char.IsControl(ch)) continue;

                    if (char.IsWhiteSpace(ch)) { curX += advance; continue; }

                    string s = ch.ToString();
                    using (var charPath = new GraphicsPath())
                    {
                        charPath.AddString(s, ffm, (int)lText.FontStyle, fontSize, new PointF(0, 0), sf);

                        float charMidX = curX + advance / 2f;
                        float targetDist = charMidX + lText.PathOffset;

                        if (totalPathLen > 0.001f) targetDist = ((targetDist % totalPathLen) + totalPathLen) % totalPathLen;

                        PathWarp.GetPointAndNormalAt(targetDist, effectiveBackbone, lengths, normals, out PointF origin, out PointF normal);

                        using (var mChar = new Matrix())
                        {
                            mChar.Translate(-(advance / 2f), -baselineY);
                            mChar.Scale(1, -1, MatrixOrder.Append);

                            float rotAngle = (float)(Math.Atan2(-normal.X, normal.Y) * 180 / Math.PI);
                            mChar.Rotate(rotAngle, MatrixOrder.Append);

                            PointF finalPos = new PointF(origin.X + normal.X * lText.VerticalOffset, origin.Y + normal.Y * lText.VerticalOffset);

                            mChar.Translate(finalPos.X, finalPos.Y, MatrixOrder.Append);
                            charPath.Transform(mChar);

                            var cBounds = charPath.GetBounds();
                            if (cBounds.Left < minX) minX = cBounds.Left;
                            if (cBounds.Top < minY) minY = cBounds.Top;
                            if (cBounds.Right > maxX) maxX = cBounds.Right;
                            if (cBounds.Bottom > maxY) maxY = cBounds.Bottom;
                            hasPoints = true;
                        }
                    }
                    curX += advance;
                }
            }

            finalBounds = hasPoints
                ? new RectangleF(minX, minY, maxX - minX, maxY - minY)
                : new RectangleF(backbonePath.Position, new SizeF(0, 0));
        }

        if (IsElementClippedOut(style.ClipRegion, finalBounds)) return;

        lText.Position = finalBounds.Location;
        lText.Size = finalBounds.Size;

        list.Add(backbonePath);
        list.Add(lText);
    }

    private static FontStyle ParseFontStyle(SvgStyleContext style)
    {
        FontStyle fstyle = FontStyle.Regular;
        string weight = style.FontWeight.ToLowerInvariant();
        string fs = style.FontStyle.ToLowerInvariant();

        if (weight == "bold" || weight == "bolder" || weight == "700" || weight == "800" || weight == "900")
            fstyle |= FontStyle.Bold;

        if (fs == "italic" || fs == "oblique")
            fstyle |= FontStyle.Italic;

        return fstyle;
    }

    private static void AddGraphicsPath(GraphicsPath gp, XElement elem, List<LaserObject> list, Matrix transform, SvgStyleContext style)
    {
        if (gp.PointCount == 0) return;

        gp.Transform(transform);
        gp.Flatten(null, AppConfiguration.Instance.SvgCurveQuality);

        var iterator = new GraphicsPathIterator(gp);
        iterator.Rewind();
        int subPathCount = iterator.SubpathCount;

        for (int i = 0; i < subPathCount; i++)
        {
            iterator.NextSubpath(out int startIndex, out int endIndex, out bool isClosed);

            if (endIndex < startIndex) continue;

            var count = endIndex - startIndex + 1;
            var points = new PointF[count];
            Array.Copy(gp.PathPoints, startIndex, points, 0, count);

            if (points.Length < 2) continue;

            float minX = points.Min(p => p.X);
            float minY = points.Min(p => p.Y);
            float maxX = points.Max(p => p.X);
            float maxY = points.Max(p => p.Y);

            var bounds = new RectangleF(minX, minY, maxX - minX, maxY - minY);
            if (IsElementClippedOut(style.ClipRegion, bounds)) continue;

            var lp = new LaserPath();
            lp.Name = (elem.Attribute("id")?.Value ?? elem.Name.LocalName) + (subPathCount > 1 ? $"_{i}" : "");
            lp.Points = new List<PointF>(points);

            if (isClosed && points.Length > 2 && points[0] != points[^1])
            {
                lp.Points.Add(points[0]);
            }

            lp.Position = new PointF(minX, minY);
            lp.Size = new SizeF(maxX - minX, maxY - minY);

            list.Add(lp);
        }
    }

    private static XElement? GetElementById(XDocument? doc, string id)
    {
        if (doc == null || string.IsNullOrEmpty(id)) return null;
        return doc.Descendants().FirstOrDefault(e => e.Attribute("id")?.Value == id);
    }

    // --- Stateful SVG Path Reader (supports compact Arc flags like "A10 10 0 0120 0") ---

    private sealed class PathReader
    {
        private readonly string _d;
        private int _pos;

        public PathReader(string d)
        {
            _d = d;
            _pos = 0;
        }

        public bool HasMore
        {
            get
            {
                SkipSeparators();
                return _pos < _d.Length;
            }
        }

        public bool NextIsCommand()
        {
            SkipSeparators();
            return _pos < _d.Length && char.IsLetter(_d[_pos]);
        }

        public char ReadCommand()
        {
            SkipSeparators();
            return _d[_pos++];
        }

        public float ReadNumber()
        {
            SkipSeparators();
            int start = _pos;
            if (_pos < _d.Length && (_d[_pos] == '+' || _d[_pos] == '-')) _pos++;

            bool hasDigits = false;
            while (_pos < _d.Length && char.IsDigit(_d[_pos]))
            {
                hasDigits = true;
                _pos++;
            }

            if (_pos < _d.Length && _d[_pos] == '.')
            {
                _pos++;
                while (_pos < _d.Length && char.IsDigit(_d[_pos]))
                {
                    hasDigits = true;
                    _pos++;
                }
            }

            if (hasDigits && _pos < _d.Length && (_d[_pos] == 'e' || _d[_pos] == 'E'))
            {
                int expSave = _pos++;
                if (_pos < _d.Length && (_d[_pos] == '+' || _d[_pos] == '-')) _pos++;
                if (_pos < _d.Length && char.IsDigit(_d[_pos]))
                {
                    while (_pos < _d.Length && char.IsDigit(_d[_pos])) _pos++;
                }
                else
                {
                    _pos = expSave;
                }
            }

            if (!hasDigits)
                throw new FormatException($"Expected number at position {start}");

            return float.Parse(_d.AsSpan(start, _pos - start), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        public bool ReadFlag()
        {
            SkipSeparators();
            if (_pos >= _d.Length || (_d[_pos] != '0' && _d[_pos] != '1'))
                throw new FormatException($"Expected arc flag at position {_pos}");
            return _d[_pos++] == '1';
        }

        private void SkipSeparators()
        {
            while (_pos < _d.Length && (char.IsWhiteSpace(_d[_pos]) || _d[_pos] == ','))
            {
                _pos++;
            }
        }
    }

    private static GraphicsPath ParsePathData(string d)
    {
        var gp = new GraphicsPath();
        var pr = new PathReader(d);
        PointF currentPoint = new PointF(0, 0);
        PointF startPoint = new PointF(0, 0);
        PointF lastControl = new PointF(0, 0);
        char lastCmd = ' ';

        while (pr.HasMore)
        {
            try
            {
                char prevCmd = lastCmd;
                char cmd;
                if (pr.NextIsCommand())
                {
                    cmd = pr.ReadCommand();
                }
                else
                {
                    if (prevCmd == ' ') break;
                    if (prevCmd == 'M') cmd = 'L';
                    else if (prevCmd == 'm') cmd = 'l';
                    else cmd = prevCmd;
                }

                lastCmd = cmd;
                bool isRel = char.IsLower(cmd);

                switch (char.ToUpper(cmd))
                {
                    case 'M':
                    {
                        var p = new PointF(pr.ReadNumber(), pr.ReadNumber());
                        if (isRel) p = Add(currentPoint, p);
                        startPoint = p;
                        currentPoint = p;
                        gp.StartFigure();
                        break;
                    }
                    case 'L':
                    {
                        var p = new PointF(pr.ReadNumber(), pr.ReadNumber());
                        if (isRel) p = Add(currentPoint, p);
                        gp.AddLine(currentPoint, p);
                        currentPoint = p;
                        break;
                    }
                    case 'H':
                    {
                        float val = pr.ReadNumber();
                        var p = new PointF(isRel ? currentPoint.X + val : val, currentPoint.Y);
                        gp.AddLine(currentPoint, p);
                        currentPoint = p;
                        break;
                    }
                    case 'V':
                    {
                        float val = pr.ReadNumber();
                        var p = new PointF(currentPoint.X, isRel ? currentPoint.Y + val : val);
                        gp.AddLine(currentPoint, p);
                        currentPoint = p;
                        break;
                    }
                    case 'C':
                    {
                        var c1 = new PointF(pr.ReadNumber(), pr.ReadNumber());
                        var c2 = new PointF(pr.ReadNumber(), pr.ReadNumber());
                        var p = new PointF(pr.ReadNumber(), pr.ReadNumber());
                        if (isRel) { c1 = Add(currentPoint, c1); c2 = Add(currentPoint, c2); p = Add(currentPoint, p); }
                        gp.AddBezier(currentPoint, c1, c2, p);
                        lastControl = c2;
                        currentPoint = p;
                        break;
                    }
                    case 'S':
                    {
                        var c1 = currentPoint;
                        if (prevCmd == 'C' || prevCmd == 'c' || prevCmd == 'S' || prevCmd == 's')
                        {
                            c1 = new PointF(2 * currentPoint.X - lastControl.X, 2 * currentPoint.Y - lastControl.Y);
                        }

                        var c2 = new PointF(pr.ReadNumber(), pr.ReadNumber());
                        var p = new PointF(pr.ReadNumber(), pr.ReadNumber());
                        if (isRel) { c2 = Add(currentPoint, c2); p = Add(currentPoint, p); }

                        gp.AddBezier(currentPoint, c1, c2, p);
                        lastControl = c2;
                        currentPoint = p;
                        break;
                    }
                    case 'Q':
                    {
                        var c1 = new PointF(pr.ReadNumber(), pr.ReadNumber());
                        var p = new PointF(pr.ReadNumber(), pr.ReadNumber());
                        if (isRel) { c1 = Add(currentPoint, c1); p = Add(currentPoint, p); }

                        var cp1 = new PointF(currentPoint.X + 2.0f / 3.0f * (c1.X - currentPoint.X), currentPoint.Y + 2.0f / 3.0f * (c1.Y - currentPoint.Y));
                        var cp2 = new PointF(p.X + 2.0f / 3.0f * (c1.X - p.X), p.Y + 2.0f / 3.0f * (c1.Y - p.Y));

                        gp.AddBezier(currentPoint, cp1, cp2, p);
                        lastControl = c1;
                        currentPoint = p;
                        break;
                    }
                    case 'T':
                    {
                        var c1 = currentPoint;
                        if (prevCmd == 'Q' || prevCmd == 'q' || prevCmd == 'T' || prevCmd == 't')
                        {
                            c1 = new PointF(2 * currentPoint.X - lastControl.X, 2 * currentPoint.Y - lastControl.Y);
                        }
                        var p = new PointF(pr.ReadNumber(), pr.ReadNumber());
                        if (isRel) p = Add(currentPoint, p);

                        var cp1 = new PointF(currentPoint.X + 2.0f / 3.0f * (c1.X - currentPoint.X), currentPoint.Y + 2.0f / 3.0f * (c1.Y - currentPoint.Y));
                        var cp2 = new PointF(p.X + 2.0f / 3.0f * (c1.X - p.X), p.Y + 2.0f / 3.0f * (c1.Y - p.Y));

                        gp.AddBezier(currentPoint, cp1, cp2, p);
                        lastControl = c1;
                        currentPoint = p;
                        break;
                    }
                    case 'A':
                    {
                        float rx = pr.ReadNumber();
                        float ry = pr.ReadNumber();
                        float angle = pr.ReadNumber();
                        bool largeArc = pr.ReadFlag();
                        bool sweep = pr.ReadFlag();
                        var p = new PointF(pr.ReadNumber(), pr.ReadNumber());
                        if (isRel) p = Add(currentPoint, p);

                        AddArcToPath(gp, currentPoint, p, rx, ry, angle, largeArc, sweep);
                        currentPoint = p;
                        break;
                    }
                    case 'Z':
                    {
                        gp.CloseFigure();
                        currentPoint = startPoint;
                        break;
                    }
                }
            }
            catch (Exception)
            {
                // Malformed path data - stop parsing cleanly, keep partial geometry.
                break;
            }
        }
        return gp;
    }

    private static void AddArcToPath(GraphicsPath gp, PointF start, PointF end, float rx, float ry, float angle, bool largeArc, bool sweep)
    {
        if (Math.Abs(start.X - end.X) < 1e-6f && Math.Abs(start.Y - end.Y) < 1e-6f)
            return;

        if (Math.Abs(rx) < 1e-6f || Math.Abs(ry) < 1e-6f)
        {
            gp.AddLine(start, end);
            return;
        }

        rx = Math.Abs(rx);
        ry = Math.Abs(ry);
        angle = angle * (float)(Math.PI / 180.0);

        float cosAngle = (float)Math.Cos(angle);
        float sinAngle = (float)Math.Sin(angle);

        float dx2 = (start.X - end.X) / 2.0f;
        float dy2 = (start.Y - end.Y) / 2.0f;
        float x1 = cosAngle * dx2 + sinAngle * dy2;
        float y1 = -sinAngle * dx2 + cosAngle * dy2;

        float radiiCheck = x1 * x1 / (rx * rx) + y1 * y1 / (ry * ry);
        if (radiiCheck > 1)
        {
            float scale = (float)Math.Sqrt(radiiCheck);
            rx *= scale;
            ry *= scale;
        }

        float denom = (rx * rx * y1 * y1) + (ry * ry * x1 * x1);
        if (denom <= 1e-12f)
        {
            gp.AddLine(start, end);
            return;
        }

        float sign = (largeArc == sweep) ? -1 : 1;
        float sq = ((rx * rx * ry * ry) - (rx * rx * y1 * y1) - (ry * ry * x1 * x1)) / denom;
        sq = Math.Max(0f, sq);
        float coef = sign * (float)Math.Sqrt(sq);
        float cx1 = coef * ((rx * y1) / ry);
        float cy1 = coef * -((ry * x1) / rx);

        float cx = cosAngle * cx1 - sinAngle * cy1 + (start.X + end.X) / 2.0f;
        float cy = sinAngle * cx1 + cosAngle * cy1 + (start.Y + end.Y) / 2.0f;

        float ux = (x1 - cx1) / rx;
        float uy = (y1 - cy1) / ry;
        float vx = (-x1 - cx1) / rx;
        float vy = (-y1 - cy1) / ry;

        float startAngle = VectorAngle(1, 0, ux, uy);
        float dAngle = VectorAngle(ux, uy, vx, vy);

        if (sweep && dAngle < 0) dAngle += (float)(Math.PI * 2);
        if (!sweep && dAngle > 0) dAngle -= (float)(Math.PI * 2);

        int segments = Math.Max(1, (int)Math.Ceiling(Math.Abs(dAngle) / (Math.PI / 2.0)));
        float delta = dAngle / segments;
        if (Math.Abs(delta) < 1e-6f) return;

        float sinHalf = (float)Math.Sin(delta / 2.0);
        if (Math.Abs(sinHalf) < 1e-8f)
        {
            gp.AddLine(start, end);
            return;
        }

        float t = (float)(8.0 / 3.0 * Math.Sin(delta / 4.0) * Math.Sin(delta / 4.0) / sinHalf);

        float cosTheta = (float)Math.Cos(startAngle);
        float sinTheta = (float)Math.Sin(startAngle);

        for (int i = 0; i < segments; i++)
        {
            float theta2 = startAngle + delta;
            float cosTheta2 = (float)Math.Cos(theta2);
            float sinTheta2 = (float)Math.Sin(theta2);

            var p0 = new PointF(cx + cosAngle * rx * cosTheta - sinAngle * ry * sinTheta,
                                cy + sinAngle * rx * cosTheta + cosAngle * ry * sinTheta);

            var pe = new PointF(cx + cosAngle * rx * cosTheta2 - sinAngle * ry * sinTheta2,
                                cy + sinAngle * rx * cosTheta2 + cosAngle * ry * sinTheta2);

            var cp1 = new PointF(p0.X - t * (cosAngle * rx * sinTheta + sinAngle * ry * cosTheta),
                                 p0.Y - t * (sinAngle * rx * sinTheta - cosAngle * ry * cosTheta));

            var cp2 = new PointF(pe.X + t * (cosAngle * rx * sinTheta2 + sinAngle * ry * cosTheta2),
                                 pe.Y + t * (sinAngle * rx * sinTheta2 - cosAngle * ry * cosTheta2));

            gp.AddBezier(p0, cp1, cp2, pe);

            startAngle = theta2;
            cosTheta = cosTheta2;
            sinTheta = sinTheta2;
        }
    }

    private static float VectorAngle(float uX, float uY, float vX, float vY)
    {
        float dot = uX * vX + uY * vY;
        float det = uX * vY - uY * vX;
        return (float)Math.Atan2(det, dot);
    }

    private static PointF Add(PointF a, PointF b) => new PointF(a.X + b.X, a.Y + b.Y);

    // --- Dimension Parsing ---

    private static float ParseDimension(string? s, float def)
    {
        if (string.IsNullOrWhiteSpace(s)) return def;
        s = s.Trim();
        string lower = s.ToLowerInvariant();
        if (lower.EndsWith("px")) return float.TryParse(s.Substring(0, s.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : def;
        if (lower.EndsWith("mm")) return float.TryParse(s.Substring(0, s.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v * (96.0f / 25.4f) : def;
        if (lower.EndsWith("cm")) return float.TryParse(s.Substring(0, s.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v * (960.0f / 25.4f) : def;
        if (lower.EndsWith("in")) return float.TryParse(s.Substring(0, s.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v * 96.0f : def;
        if (lower.EndsWith("pt")) return float.TryParse(s.Substring(0, s.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v * (96.0f / 72.0f) : def;
        if (lower.EndsWith("pc")) return float.TryParse(s.Substring(0, s.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v * 16.0f : def;
        if (lower.EndsWith("%")) return def;

        if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float res)) return res;
        return def;
    }

    private static float[] ParseNumbers(string s)
    {
        if (string.IsNullOrEmpty(s)) return Array.Empty<float>();

        var list = new List<float>();
        string pattern = @"([-+]?[0-9]*\.?[0-9]+([eE][-+]?[0-9]+)?)";
        foreach (Match m in Regex.Matches(s, pattern))
        {
            if (float.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float val))
                list.Add(val);
        }
        return list.ToArray();
    }

    // --- Transform Parsing ---

    private static Matrix ParseTransform(string t)
    {
        var mat = new Matrix();
        if (string.IsNullOrWhiteSpace(t)) return mat;

        var matches = FuncRegex.Matches(t);
        foreach (Match m in matches)
        {
            string name = m.Groups[1].Value.ToLower();
            string args = m.Groups[2].Value;
            var nums = ParseNumbers(args);

            switch (name)
            {
                case "matrix":
                    if (nums.Length == 6)
                    {
                        using var mm = new Matrix(nums[0], nums[1], nums[2], nums[3], nums[4], nums[5]);
                        mat.Multiply(mm);
                    }
                    break;
                case "translate":
                    if (nums.Length == 1) mat.Translate(nums[0], 0);
                    else if (nums.Length >= 2) mat.Translate(nums[0], nums[1]);
                    break;
                case "scale":
                    if (nums.Length == 1) mat.Scale(nums[0], nums[0]);
                    else if (nums.Length >= 2) mat.Scale(nums[0], nums[1]);
                    break;
                case "rotate":
                    if (nums.Length == 1) mat.Rotate(nums[0]);
                    else if (nums.Length == 3)
                    {
                        mat.Translate(nums[1], nums[2]);
                        mat.Rotate(nums[0]);
                        mat.Translate(-nums[1], -nums[2]);
                    }
                    break;
                case "skewx":
                    if (nums.Length == 1) mat.Shear((float)Math.Tan(nums[0] * Math.PI / 180.0), 0);
                    break;
                case "skewy":
                    if (nums.Length == 1) mat.Shear(0, (float)Math.Tan(nums[0] * Math.PI / 180.0));
                    break;
            }
        }
        return mat;
    }

    private static string ValidateFont(string? fontFamily)
    {
        if (string.IsNullOrEmpty(fontFamily)) return "Arial";

        fontFamily = fontFamily.Trim('\'', '"');

        if (fontFamily.Equals("sans-serif", StringComparison.OrdinalIgnoreCase)) return FontFamily.GenericSansSerif.Name;
        if (fontFamily.Equals("serif", StringComparison.OrdinalIgnoreCase)) return FontFamily.GenericSerif.Name;
        if (fontFamily.Equals("monospace", StringComparison.OrdinalIgnoreCase)) return FontFamily.GenericMonospace.Name;

        try
        {
            using var ff = new FontFamily(fontFamily);
            return ff.Name;
        }
        catch
        {
            return "Arial";
        }
    }
}
