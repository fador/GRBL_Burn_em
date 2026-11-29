/*
 * Copyright (c) 2025 Marko Viitanen (Fador) and the project contributors. All rights reserved.
 * Licensed under the MIT License. See LICENSE file in the project root for full license information.
 *
 * This file is part of the GRBL Burn'Em laser control software
 */
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using grbl_burn_em.Data;
using grbl_burn_em.Data.Pdf;
using Xunit;

namespace grbl_burn_em.Tests
{
    public class PdfFixesTests
    {
        private static PdfImportResult BuildAndImportPdf(
            string rootExtra,
            string pageExtra,
            string contentStream,
            string extraObjects = "")
        {
            using var ms = new MemoryStream();
            using var writer = new StreamWriter(ms, Encoding.ASCII);
            writer.NewLine = "\n";
            writer.Write("%PDF-1.4\n");
            writer.Flush();

            var offsets = new SortedDictionary<int, long>();

            void WriteObj(int id, string body)
            {
                writer.Flush();
                offsets[id] = ms.Position;
                writer.Write($"{id} 0 obj\n{body}\nendobj\n");
            }

            WriteObj(1, $"<< /Type /Catalog /Pages 2 0 R {rootExtra} >>");
            WriteObj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
            WriteObj(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] {pageExtra} /Contents 4 0 R >>");
            WriteObj(4, $"<< /Length {contentStream.Length} >>\nstream\n{contentStream}\nendstream");

            if (!string.IsNullOrEmpty(extraObjects))
            {
                // Allow caller to supply objects starting at id 5 using custom helper
            }

            writer.Flush();
            long startXref = ms.Position;
            int maxId = offsets.Keys.Count;
            writer.Write($"xref\n0 {maxId + 1}\n0000000000 65535 f \n");
            for (int id = 1; id <= maxId; id++)
            {
                writer.Write(string.Format("{0:D10} 00000 n \n", offsets[id]));
            }
            writer.Write($"trailer\n<< /Size {maxId + 1} /Root 1 0 R >>\nstartxref\n{startXref}\n%%EOF");
            writer.Flush();

            string pdfPath = Path.GetTempFileName() + ".pdf";
            File.WriteAllBytes(pdfPath, ms.ToArray());
            try
            {
                return PdfImporter.Import(pdfPath);
            }
            finally
            {
                if (File.Exists(pdfPath)) File.Delete(pdfPath);
            }
        }

        private static PdfImportResult BuildCustomPdf(List<(int Id, string Body)> objectsList, int rootId = 1)
        {
            using var ms = new MemoryStream();
            using var writer = new StreamWriter(ms, Encoding.ASCII);
            writer.NewLine = "\n";
            writer.Write("%PDF-1.4\n");
            writer.Flush();

            var offsets = new SortedDictionary<int, long>();
            int maxId = 0;
            foreach (var (id, body) in objectsList)
            {
                writer.Flush();
                offsets[id] = ms.Position;
                writer.Write($"{id} 0 obj\n{body}\nendobj\n");
                if (id > maxId) maxId = id;
            }

            writer.Flush();
            long startXref = ms.Position;
            writer.Write($"xref\n0 {maxId + 1}\n0000000000 65535 f \n");
            for (int id = 1; id <= maxId; id++)
            {
                if (offsets.TryGetValue(id, out long off))
                    writer.Write(string.Format("{0:D10} 00000 n \n", off));
                else
                    writer.Write("0000000000 65535 f \n");
            }
            writer.Write($"trailer\n<< /Size {maxId + 1} /Root {rootId} 0 R >>\nstartxref\n{startXref}\n%%EOF");
            writer.Flush();

            string pdfPath = Path.GetTempFileName() + ".pdf";
            File.WriteAllBytes(pdfPath, ms.ToArray());
            try
            {
                return PdfImporter.Import(pdfPath);
            }
            finally
            {
                if (File.Exists(pdfPath)) File.Delete(pdfPath);
            }
        }

        [Fact]
        public void TestTJ_WithOctalAndSpacing()
        {
            string content = "BT /F1 10 Tf 10 10 Td [(\\101) 500 (\\102)] TJ ET";
            var result = BuildAndImportPdf("", "", content);

            Assert.Equal(2, result.Objects.Count);
            var txtA = result.Objects[0] as LaserText;
            var txtB = result.Objects[1] as LaserText;

            Assert.NotNull(txtA);
            Assert.NotNull(txtB);
            Assert.Equal("A", txtA!.Text);
            Assert.Equal("B", txtB!.Text);

            double scale = 25.4 / 72.0;
            Assert.Equal(10 * scale, txtA.Position.X, 1);
            Assert.True(txtB.Position.X > txtA.Position.X, "B should be to the right of A");
        }

        [Fact]
        public void TestColor_CMYK_Gray()
        {
            string content = "1 0 0 0 k 0 0 10 10 re f 0.5 g 20 20 10 10 re f";
            var result = BuildAndImportPdf("", "", content);
            Assert.Equal(2, result.Objects.Count);

            string whiteContent = "0 0 0 0 k 0 0 10 10 re f";
            var whiteResult = BuildAndImportPdf("", "", whiteContent);
            Assert.Empty(whiteResult.Objects);
        }

        [Fact]
        public void TestHiddenOcgLayersAndNestedBmcStayHidden()
        {
            // OCG 5 is OFF, OCG 6 is ON.
            // Properties maps /MC0 -> 5 0 R, /MC1 -> 6 0 R
            // Also nest a /Span BMC ... EMC inside /OC /MC0 BDC ... EMC to ensure EMC restores correctly!
            string content =
                "/OC /MC0 BDC\n" +
                "  10 10 20 20 re S\n" +
                "  /Span BMC 30 30 10 10 re S EMC\n" +
                "  40 40 15 15 re S\n" +
                "EMC\n" +
                "/OC /MC1 BDC\n" +
                "  70 70 25 25 re S\n" +
                "EMC\n" +
                "120 120 10 10 re S\n";

            var result = BuildCustomPdf(new List<(int, string)>
            {
                (1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R 6 0 R] /D << /BaseState /ON /OFF [5 0 R] >> >> >>"),
                (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Properties << /MC0 5 0 R /MC1 6 0 R >> >> /Contents 4 0 R >>"),
                (4, $"<< /Length {content.Length} >>\nstream\n{content}\nendstream"),
                (5, "<< /Type /OCG /Name (HiddenLayer) >>"),
                (6, "<< /Type /OCG /Name (VisibleLayer) >>")
            });

            // Only the 25x25 in /MC1 and 10x10 after EMC should remain
            Assert.Equal(2, result.Objects.Count);
            double scale = 25.4 / 72.0;
            Assert.Equal(70 * scale, result.Objects[0].Position.X, 1);
            Assert.Equal(120 * scale, result.Objects[1].Position.X, 1);
        }

        [Fact]
        public void TestZeroAlphaAndColorSpaceWhiteFiltering_AndWhiteFillBlackStroke()
        {
            string content =
                "/GS0 gs 0 0 20 20 re f\n" +                   // ca=0 -> hidden fill
                "/GS1 gs 10 10 20 20 re f\n" +                 // ca=1 -> visible fill
                "/DeviceGray cs 1 scn 30 30 15 15 re f\n" +    // white via cs+scn -> hidden
                "1 1 1 rg 0 0 0 RG 50 50 30 30 re B\n";        // white fill + black stroke -> visible!

            var result = BuildCustomPdf(new List<(int, string)>
            {
                (1, "<< /Type /Catalog /Pages 2 0 R >>"),
                (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /ExtGState << /GS0 << /ca 0 /CA 0 >> /GS1 << /ca 1 /CA 1 >> >> >> /Contents 4 0 R >>"),
                (4, $"<< /Length {content.Length} >>\nstream\n{content}\nendstream")
            });

            Assert.Equal(2, result.Objects.Count);
            double scale = 25.4 / 72.0;
            Assert.Equal(10 * scale, result.Objects[0].Position.X, 1);
            Assert.Equal(50 * scale, result.Objects[1].Position.X, 1);
        }

        [Fact]
        public void TestFormXObjects_VisibleImportedAndHiddenOcgSkipped()
        {
            string visibleForm = "0 0 20 10 re S";
            string hiddenForm = "0 0 40 40 re S";
            string pageContent =
                "1 0 0 1 30 40 cm\n" +
                "/FM_VIS Do\n" +
                "/FM_HID Do\n";

            var result = BuildCustomPdf(new List<(int, string)>
            {
                (1, "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [7 0 R] /D << /BaseState /ON /OFF [7 0 R] >> >> >>"),
                (2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
                (3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /XObject << /FM_VIS 5 0 R /FM_HID 6 0 R >> >> /Contents 4 0 R >>"),
                (4, $"<< /Length {pageContent.Length} >>\nstream\n{pageContent}\nendstream"),
                (5, $"<< /Type /XObject /Subtype /Form /BBox [0 0 50 50] /Matrix [1 0 0 1 10 5] /Length {visibleForm.Length} >>\nstream\n{visibleForm}\nendstream"),
                (6, $"<< /Type /XObject /Subtype /Form /BBox [0 0 50 50] /OC 7 0 R /Length {hiddenForm.Length} >>\nstream\n{hiddenForm}\nendstream"),
                (7, "<< /Type /OCG /Name (HiddenFormLayer) >>")
            });

            Assert.Single(result.Objects);
            double scale = 25.4 / 72.0;
            // Page cm (30,40) + Form Matrix (10,5) -> (40,45)
            Assert.Equal(40 * scale, result.Objects[0].Position.X, 1);
            Assert.Equal(45 * scale, result.Objects[0].Position.Y, 1);
        }

        [Fact]
        public void TestClippingRegionAndAxisAlignedLineAndNegativeRect()
        {
            // Clip to [20, 20, 60, 60]
            // Line completely outside (5,5 -> 15,5): hidden
            // Horizontal line inside clip (25,30 -> 55,30): kept!
            // Rect with negative width/height (50,50,-10,-10): normalized -> at (40,40,10,10), kept!
            string content =
                "q 20 20 40 40 re W n\n" +
                "5 5 m 15 5 l S\n" +
                "25 30 m 55 30 l S\n" +
                "50 50 -10 -10 re S\n" +
                "Q";

            var result = BuildAndImportPdf("", "", content);

            Assert.Equal(2, result.Objects.Count);
            double scale = 25.4 / 72.0;
            Assert.Equal(25 * scale, result.Objects[0].Position.X, 1);
            Assert.Equal(40 * scale, result.Objects[1].Position.X, 1);
            Assert.Equal(10 * scale, result.Objects[1].Size.Width, 1);
        }

        [Fact]
        public void TestInheritedPageMediaBoxAndRotatedText()
        {
            // /MediaBox on /Pages instead of /Page, plus 90-deg Tm text and TL + T*
            string content =
                "BT /F1 12 Tf 14 TL 0 1 -1 0 50 60 Tm (Top) Tj T* (Next) Tj ET";

            var result = BuildCustomPdf(new List<(int, string)>
            {
                (1, "<< /Type /Catalog /Pages 2 0 R >>"),
                (2, "<< /Type /Pages /MediaBox [0 0 200 200] /Kids [3 0 R] /Count 1 >>"),
                (3, "<< /Type /Page /Parent 2 0 R /Contents 4 0 R >>"),
                (4, $"<< /Length {content.Length} >>\nstream\n{content}\nendstream")
            });

            Assert.Equal(2, result.Objects.Count);
            var t1 = Assert.IsType<LaserText>(result.Objects[0]);
            var t2 = Assert.IsType<LaserText>(result.Objects[1]);
            Assert.Equal("Top", t1.Text);
            Assert.Equal("Next", t2.Text);
            Assert.Equal(90f, t1.Rotation, 1);
            Assert.True(t2.Position.X > t1.Position.X, "T* with 90deg rotated Tm advances along +X");
        }

        [Fact]
        public void TestIncrementalXrefUpdate_DoesNotOverwriteWithPrev()
        {
            using var ms = new MemoryStream();
            using var writer = new StreamWriter(ms, Encoding.ASCII);
            writer.NewLine = "\n";
            writer.Write("%PDF-1.4\n");
            writer.Flush();

            long off1 = ms.Position;
            writer.Write("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
            writer.Flush();
            long off2 = ms.Position;
            writer.Write("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
            writer.Flush();
            long off3 = ms.Position;
            writer.Write("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R >>\nendobj\n");
            writer.Flush();

            string oldStream = "10 10 10 10 re S";
            long off4Old = ms.Position;
            writer.Write($"4 0 obj\n<< /Length {oldStream.Length} >>\nstream\n{oldStream}\nendstream\nendobj\n");
            writer.Flush();

            long xref1 = ms.Position;
            writer.Write("xref\n0 5\n0000000000 65535 f \n");
            writer.Write($"{off1:D10} 00000 n \n{off2:D10} 00000 n \n{off3:D10} 00000 n \n{off4Old:D10} 00000 n \n");
            writer.Write($"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{xref1}\n%%EOF\n");
            writer.Flush();

            // Incremental update overrides object 4 with a 77x77 rect at (60, 60)
            string newStream = "60 60 77 77 re S";
            long off4New = ms.Position;
            writer.Write($"4 0 obj\n<< /Length {newStream.Length} >>\nstream\n{newStream}\nendstream\nendobj\n");
            writer.Flush();

            long xref2 = ms.Position;
            writer.Write("xref\n4 1\n");
            writer.Write($"{off4New:D10} 00000 n \n");
            writer.Write($"trailer\n<< /Size 5 /Root 1 0 R /Prev {xref1} >>\nstartxref\n{xref2}\n%%EOF");
            writer.Flush();

            string pdfPath = Path.GetTempFileName() + ".pdf";
            File.WriteAllBytes(pdfPath, ms.ToArray());
            try
            {
                var result = PdfImporter.Import(pdfPath);
                Assert.Single(result.Objects);
                double scale = 25.4 / 72.0;
                Assert.Equal(77 * scale, result.Objects[0].Size.Width, 1);
                Assert.Equal(60 * scale, result.Objects[0].Position.X, 1);
            }
            finally
            {
                if (File.Exists(pdfPath)) File.Delete(pdfPath);
            }
        }
    }
}
