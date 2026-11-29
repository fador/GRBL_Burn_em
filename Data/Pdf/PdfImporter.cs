/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;

namespace grbl_burn_em.Data.Pdf
{
    public class PdfImportResult
    {
        public List<LaserObject> Objects { get; set; } = new List<LaserObject>();
        public List<string> Warnings { get; set; } = new List<string>();
        public bool Success => Objects.Count > 0;
    }

    public class PdfImporter
    {
        public static PdfImportResult Import(string filePath)
        {
            var result = new PdfImportResult();
            var reader = new PdfReader(filePath);
            var objects = new List<LaserObject>();

            try
            {
                var pages = reader.GetPages();
                if (pages.Count == 0)
                {
                    result.Warnings.Add("No pages found in PDF document (GetPages returned empty).");
                }

                float pageOffsetX = 0f;
                foreach (var pageObj in pages)
                {
                    if (pageObj is not PdfDictionary page) continue;

                    byte[] contentData = GetPageContent(reader, page, result.Warnings);
                    if (contentData == null || contentData.Length == 0)
                    {
                        result.Warnings.Add("Page content stream is empty.");
                        continue;
                    }

                    var resources = reader.Resolve(page.Get("Resources")) as PdfDictionary ?? new PdfDictionary();

                    RectangleF mediaBox = ParseBox(reader, page.Get("MediaBox"));
                    RectangleF cropBox = ParseBox(reader, page.Get("CropBox"));

                    RectangleF clipBox = mediaBox;
                    if (!cropBox.IsEmpty)
                    {
                        clipBox = mediaBox.IsEmpty ? cropBox : RectangleF.Intersect(mediaBox, cropBox);
                    }

                    var parser = new PdfContentParser(reader, resources, clipBox);
                    var pageObjects = parser.Parse(contentData);
                    result.Warnings.AddRange(parser.Warnings);

                    // Offset multi-page imports horizontally so pages don't stack on top of page 0
                    if (pageOffsetX > 0f)
                    {
                        foreach (var obj in pageObjects)
                        {
                            obj.Position = new PointF(obj.Position.X + pageOffsetX, obj.Position.Y);
                            if (obj is LaserPath lp)
                            {
                                for (int i = 0; i < lp.Points.Count; i++)
                                {
                                    lp.Points[i] = new PointF(lp.Points[i].X + pageOffsetX, lp.Points[i].Y);
                                }
                            }
                        }
                    }

                    objects.AddRange(pageObjects);

                    float pageWidthPt = !clipBox.IsEmpty ? clipBox.Width : (!mediaBox.IsEmpty ? mediaBox.Width : 612f);
                    pageOffsetX += Math.Max(50f, pageWidthPt) + 20f;
                }
            }
            catch (Exception ex)
            {
                result.Warnings.Add($"Critical error during import: {ex.Message}");
            }

            result.Warnings.AddRange(reader.Warnings);

            // Convert Units: PDF is 72 DPI (Points). 1 Point = 25.4 / 72 mm.
            float scale = 25.4f / 72.0f;

            foreach (var obj in objects)
            {
                obj.Position = new PointF(obj.Position.X * scale, obj.Position.Y * scale);
                obj.Size = new SizeF(obj.Size.Width * scale, obj.Size.Height * scale);

                if (obj is LaserPath lp)
                {
                    for (int i = 0; i < lp.Points.Count; i++)
                    {
                        lp.Points[i] = new PointF(lp.Points[i].X * scale, lp.Points[i].Y * scale);
                    }
                }
                if (obj is LaserText lt)
                {
                    lt.FontSize *= scale;
                    obj.Size = new SizeF(obj.Size.Width, lt.FontSize);
                }
            }

            // Final Safety Filter: Remove objects that are zero in both width and height
            objects.RemoveAll(o => Math.Abs(o.Size.Width) < 0.001f && Math.Abs(o.Size.Height) < 0.001f);

            result.Objects = objects;
            return result;
        }

        private static RectangleF ParseBox(PdfReader reader, PdfObject? boxObj)
        {
            var boxArr = reader.Resolve(boxObj) as PdfArray;
            if (boxArr == null || boxArr.Items.Count < 4) return RectangleF.Empty;

            float x1 = (float)((reader.Resolve(boxArr.Items[0]) as PdfNumber)?.RealValue ?? 0);
            float y1 = (float)((reader.Resolve(boxArr.Items[1]) as PdfNumber)?.RealValue ?? 0);
            float x2 = (float)((reader.Resolve(boxArr.Items[2]) as PdfNumber)?.RealValue ?? 0);
            float y2 = (float)((reader.Resolve(boxArr.Items[3]) as PdfNumber)?.RealValue ?? 0);

            float minX = Math.Min(x1, x2);
            float minY = Math.Min(y1, y2);
            float w = Math.Abs(x2 - x1);
            float h = Math.Abs(y2 - y1);
            return (w > 0 && h > 0) ? new RectangleF(minX, minY, w, h) : RectangleF.Empty;
        }

        private static byte[] GetPageContent(PdfReader reader, PdfDictionary page, List<string> warnings)
        {
            var contentsRef = page.Get("Contents");
            if (contentsRef == null)
            {
                warnings.Add("Page has no Contents (Key not found).");
                return Array.Empty<byte>();
            }

            var contents = reader.Resolve(contentsRef);

            if (contents is PdfStream stream)
            {
                return stream.Data;
            }
            else if (contents is PdfArray arr)
            {
                var combined = new List<byte>();
                foreach (var item in arr.Items)
                {
                    var part = reader.Resolve(item);
                    if (part is PdfStream ps)
                    {
                        combined.AddRange(ps.Data);
                        combined.Add((byte)' ');
                    }
                    else
                    {
                        warnings.Add($"Page Content array item was not a stream: {part?.GetType().Name}");
                    }
                }
                return combined.ToArray();
            }

            warnings.Add($"Page Contents was neither Stream nor Array: {contents?.GetType().Name}");
            return Array.Empty<byte>();
        }
    }
}
