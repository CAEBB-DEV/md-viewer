using System;
using System.Collections.Generic;
using System.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace MdViewer.Export;

/// <summary>
/// Exporta el modelo Markdown a PowerPoint (.pptx y .ppsx) dividiendo por encabezados o separadores.
/// </summary>
internal static class PptxExporter
{
    const long SlideWidth = 12192000L;   // 16:9 (13.333 in)
    const long SlideHeight = 6858000L;   // 7.5 in
    const long MarginX = 685800L;
    const long ContentWidth = SlideWidth - MarginX * 2;

    public static void Export(IReadOnlyList<MdBlock> blocks, string outputPath, bool isSlideshow, ExportOptions options)
    {
        var slides = MarkdownDocModel.BuildSlides(blocks, options.SlideSplitMode);
        if (slides.Count == 0)
        {
            slides = [new SlideContent(options.Title ?? "Documento", [], null)];
        }

        var docType = isSlideshow ? PresentationDocumentType.Slideshow : PresentationDocumentType.Presentation;
        using var doc = PresentationDocument.Create(outputPath, docType);
        var presPart = doc.AddPresentationPart();

        var masterPart = CreateSlideMasterPart(presPart);
        var layoutPart = masterPart.SlideLayoutParts.First();

        presPart.Presentation = new P.Presentation(
            new P.SlideMasterIdList(new P.SlideMasterId { Id = 2147483648U, RelationshipId = presPart.GetIdOfPart(masterPart) }),
            new P.SlideIdList(),
            new P.SlideSize { Cx = (int)SlideWidth, Cy = (int)SlideHeight, Type = P.SlideSizeValues.Screen16x9 },
            new P.NotesSize { Cx = 6858000, Cy = 9144000 });

        var slideIdList = presPart.Presentation.SlideIdList!;
        uint nextSlideId = 256;
        var slideNum = 0;

        foreach (var slide in slides)
        {
            slideNum++;
            var slidePart = presPart.AddNewPart<SlidePart>($"rIdSlide{slideNum}");
            slidePart.AddPart(layoutPart);

            var shapeTree = new P.ShapeTree(
                new P.NonVisualGroupShapeProperties(
                    new P.NonVisualDrawingProperties { Id = 1, Name = "" },
                    new P.NonVisualGroupShapeDrawingProperties(),
                    new P.ApplicationNonVisualDrawingProperties()),
                new P.GroupShapeProperties(new A.TransformGroup()));

            uint shapeId = 2;
            long bodyTop = 550000L;

            if (!string.IsNullOrWhiteSpace(slide.Title))
            {
                shapeTree.Append(BuildTextShape(
                    shapeId++,
                    "Título",
                    P.PlaceholderValues.Title,
                    MarginX,
                    380000L,
                    ContentWidth,
                    950000L,
                    [new A.Paragraph(new A.Run(new A.RunProperties { Bold = true, FontSize = 3200 }, new A.Text(slide.Title)))]));
                bodyTop = 1480000L;
            }

            var tables = slide.BodyBlocks.OfType<MdTable>().ToList();
            var nonTableBlocks = slide.BodyBlocks.Where(b => b is not MdTable).ToList();

            if (nonTableBlocks.Count > 0)
            {
                var bodyHeight = tables.Count > 0 ? 2500000L : (SlideHeight - bodyTop - 450000L);
                var paragraphs = BuildBodyParagraphs(nonTableBlocks, slidePart);
                if (paragraphs.Count > 0)
                {
                    shapeTree.Append(BuildTextShape(
                        shapeId++,
                        "Contenido",
                        P.PlaceholderValues.Body,
                        MarginX,
                        bodyTop,
                        ContentWidth,
                        bodyHeight,
                        paragraphs));
                    bodyTop += bodyHeight + 180000L;
                }
            }

            foreach (var table in tables)
            {
                var tableHeight = Math.Max(1200000L, Math.Min(2800000L, SlideHeight - bodyTop - 350000L));
                shapeTree.Append(BuildTableFrame(shapeId++, table, slidePart, MarginX, bodyTop, ContentWidth, tableHeight));
                bodyTop += tableHeight + 180000L;
            }

            slidePart.Slide = new P.Slide(new P.CommonSlideData(shapeTree));

            if (!string.IsNullOrWhiteSpace(slide.Notes))
            {
                var notesPart = slidePart.AddNewPart<NotesSlidePart>($"rIdNotes{slideNum}");
                notesPart.NotesSlide = new P.NotesSlide(
                    new P.CommonSlideData(
                        new P.ShapeTree(
                            new P.NonVisualGroupShapeProperties(
                                new P.NonVisualDrawingProperties { Id = 1, Name = "" },
                                new P.NonVisualGroupShapeDrawingProperties(),
                                new P.ApplicationNonVisualDrawingProperties()),
                            new P.GroupShapeProperties(new A.TransformGroup()),
                            BuildTextShape(
                                2,
                                "Notas",
                                P.PlaceholderValues.Body,
                                685800L,
                                4343400L,
                                5486400L,
                                4114800L,
                                [new A.Paragraph(new A.Run(new A.Text(slide.Notes)))]))));
            }

            slideIdList.Append(new P.SlideId
            {
                Id = nextSlideId++,
                RelationshipId = presPart.GetIdOfPart(slidePart),
            });
        }
    }

    static List<A.Paragraph> BuildBodyParagraphs(IReadOnlyList<MdBlock> blocks, SlidePart slidePart)
    {
        var result = new List<A.Paragraph>();

        foreach (var block in blocks)
        {
            switch (block)
            {
                case MdHeading h:
                    var hPara = new A.Paragraph(new A.ParagraphProperties(new A.NoBullet()));
                    AppendRuns(hPara, h.Inlines, slidePart, fontSizeHundredths: Math.Max(1800, 2600 - h.Level * 150), forceBold: true);
                    result.Add(hPara);
                    break;

                case MdParagraph p:
                    var pPara = new A.Paragraph(new A.ParagraphProperties(new A.NoBullet()));
                    AppendRuns(pPara, p.Inlines, slidePart, fontSizeHundredths: 1800, forceBold: false);
                    result.Add(pPara);
                    break;

                case MdList list:
                    AppendListParagraphs(list, result, slidePart, level: 0);
                    break;

                case MdQuote q:
                    var qt = MarkdownDocModel.ExtractQuotePlainText(q);
                    if (qt.Length > 0)
                    {
                        var qPara = new A.Paragraph(new A.ParagraphProperties(new A.NoBullet()) { LeftMargin = 228600 });
                        qPara.Append(new A.Run(new A.RunProperties { Italic = true, FontSize = 1700 }, new A.Text(qt)));
                        result.Add(qPara);
                    }
                    break;

                case MdCodeBlock code:
                    foreach (var line in code.Code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
                    {
                        var cPara = new A.Paragraph(new A.ParagraphProperties(new A.NoBullet()));
                        cPara.Append(new A.Run(
                            new A.RunProperties(new A.LatinFont { Typeface = "Consolas" }) { FontSize = 1400 },
                            new A.Text(line)));
                        result.Add(cPara);
                    }
                    break;
            }
        }

        return result;
    }

    static void AppendListParagraphs(MdList list, List<A.Paragraph> result, SlidePart slidePart, int level)
    {
        var clamped = Math.Clamp(level, 0, 4);
        foreach (var item in list.Items)
        {
            if (item.PrimaryInlines.Count > 0)
            {
                var pPr = new A.ParagraphProperties { Level = clamped };
                pPr.Append(list.IsOrdered
                    ? new A.AutoNumberedBullet { Type = A.TextAutoNumberSchemeValues.ArabicPeriod }
                    : new A.CharacterBullet { Char = "•" });

                var para = new A.Paragraph(pPr);
                AppendRuns(para, item.PrimaryInlines, slidePart, fontSizeHundredths: Math.Max(1400, 1800 - clamped * 150), forceBold: false);
                result.Add(para);
            }

            foreach (var nested in item.NestedLists)
            {
                AppendListParagraphs(nested, result, slidePart, level + 1);
            }
        }
    }

    static void AppendRuns(A.Paragraph para, IReadOnlyList<MdInline> inlines, SlidePart slidePart, int fontSizeHundredths, bool forceBold)
    {
        foreach (var inline in inlines)
        {
            var rPr = new A.RunProperties { FontSize = fontSizeHundredths };
            if (forceBold || inline.Bold) rPr.Bold = true;
            if (inline.Italic) rPr.Italic = true;
            if (inline.Strike) rPr.Strike = A.TextStrikeValues.SingleStrike;
            if (inline.Code) rPr.Append(new A.LatinFont { Typeface = "Consolas" });
            if (!string.IsNullOrWhiteSpace(inline.LinkUrl) && Uri.TryCreate(inline.LinkUrl, UriKind.Absolute, out var uri))
            {
                var rel = slidePart.AddHyperlinkRelationship(uri, true);
                rPr.Append(new A.HyperlinkOnClick { Id = rel.Id });
            }

            para.Append(new A.Run(rPr, new A.Text(inline.Text.Replace('\n', ' '))));
        }
    }

    static P.Shape BuildTextShape(
        uint id,
        string name,
        P.PlaceholderValues placeholderType,
        long x,
        long y,
        long cx,
        long cy,
        IEnumerable<A.Paragraph> paragraphs)
    {
        var textBody = new P.TextBody(
            new A.BodyProperties { Wrap = A.TextWrappingValues.Square },
            new A.ListStyle());
        foreach (var p in paragraphs) textBody.Append(p);

        return new P.Shape(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = name },
                new P.NonVisualShapeDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties(new P.PlaceholderShape { Type = placeholderType })),
            new P.ShapeProperties(new A.Transform2D(
                new A.Offset { X = x, Y = y },
                new A.Extents { Cx = cx, Cy = cy })),
            textBody);
    }

    static P.GraphicFrame BuildTableFrame(uint id, MdTable model, SlidePart slidePart, long x, long y, long cx, long cy)
    {
        var colCount = Math.Max(1, model.Rows.Max(r => r.Count));
        var colWidth = cx / colCount;
        var rowHeight = Math.Max(320000L, cy / Math.Max(1, model.Rows.Count));

        var grid = new A.TableGrid();
        for (var c = 0; c < colCount; c++) grid.Append(new A.GridColumn { Width = colWidth });

        var table = new A.Table(new A.TableProperties { FirstRow = model.HasHeader, BandRow = true }, grid);
        for (var r = 0; r < model.Rows.Count; r++)
        {
            var isHeader = model.HasHeader && r == 0;
            var tr = new A.TableRow { Height = rowHeight };
            for (var c = 0; c < colCount; c++)
            {
                var cellInlines = c < model.Rows[r].Count ? model.Rows[r][c] : [];
                var para = new A.Paragraph();
                if (cellInlines.Count > 0) AppendRuns(para, cellInlines, slidePart, fontSizeHundredths: 1400, forceBold: isHeader);
                else para.Append(new A.EndParagraphRunProperties());

                tr.Append(new A.TableCell(
                    new A.TextBody(new A.BodyProperties(), new A.ListStyle(), para),
                    new A.TableCellProperties()));
            }
            table.Append(tr);
        }

        return new P.GraphicFrame(
            new P.NonVisualGraphicFrameProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = "Tabla" },
                new P.NonVisualGraphicFrameDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.Transform(new A.Offset { X = x, Y = y }, new A.Extents { Cx = cx, Cy = cy }),
            new A.Graphic(new A.GraphicData(table) { Uri = "http://schemas.openxmlformats.org/drawingml/2006/table" }));
    }

    static SlideMasterPart CreateSlideMasterPart(PresentationPart presPart)
    {
        var masterPart = presPart.AddNewPart<SlideMasterPart>("rIdMaster1");
        var layoutPart = masterPart.AddNewPart<SlideLayoutPart>("rIdLayout1");
        var themePart = masterPart.AddNewPart<ThemePart>("rIdTheme1");

        themePart.Theme = new A.Theme(
            new A.ThemeElements(
                new A.ColorScheme(
                    new A.Dark1Color(new A.SystemColor { Val = A.SystemColorValues.WindowText, LastColor = "000000" }),
                    new A.Light1Color(new A.SystemColor { Val = A.SystemColorValues.Window, LastColor = "FFFFFF" }),
                    new A.Dark2Color(new A.RgbColorModelHex { Val = "1F2328" }),
                    new A.Light2Color(new A.RgbColorModelHex { Val = "F6F8FA" }),
                    new A.Accent1Color(new A.RgbColorModelHex { Val = "0969DA" }),
                    new A.Accent2Color(new A.RgbColorModelHex { Val = "1A7F37" }),
                    new A.Accent3Color(new A.RgbColorModelHex { Val = "8250DF" }),
                    new A.Accent4Color(new A.RgbColorModelHex { Val = "9A6700" }),
                    new A.Accent5Color(new A.RgbColorModelHex { Val = "CF222E" }),
                    new A.Accent6Color(new A.RgbColorModelHex { Val = "59636E" }),
                    new A.Hyperlink(new A.RgbColorModelHex { Val = "0969DA" }),
                    new A.FollowedHyperlinkColor(new A.RgbColorModelHex { Val = "8250DF" }))
                { Name = "MD Viewer" },
                new A.FontScheme(
                    new A.MajorFont(new A.LatinFont { Typeface = "Segoe UI" }, new A.EastAsianFont { Typeface = "" }, new A.ComplexScriptFont { Typeface = "" }),
                    new A.MinorFont(new A.LatinFont { Typeface = "Segoe UI" }, new A.EastAsianFont { Typeface = "" }, new A.ComplexScriptFont { Typeface = "" }))
                { Name = "MD Viewer" },
                new A.FormatScheme(
                    new A.FillStyleList(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })),
                    new A.LineStyleList(new A.Outline(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })) { Width = 9525 }),
                    new A.EffectStyleList(new A.EffectStyle(new A.EffectList())),
                    new A.BackgroundFillStyleList(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })))
                { Name = "MD Viewer" }))
        { Name = "MD Viewer" };

        layoutPart.AddPart(masterPart);
        layoutPart.SlideLayout = new P.SlideLayout(
            new P.CommonSlideData(
                new P.ShapeTree(
                    new P.NonVisualGroupShapeProperties(
                        new P.NonVisualDrawingProperties { Id = 1, Name = "" },
                        new P.NonVisualGroupShapeDrawingProperties(),
                        new P.ApplicationNonVisualDrawingProperties()),
                    new P.GroupShapeProperties(new A.TransformGroup()))))
        { Type = P.SlideLayoutValues.Text };

        masterPart.SlideMaster = new P.SlideMaster(
            new P.CommonSlideData(
                new P.ShapeTree(
                    new P.NonVisualGroupShapeProperties(
                        new P.NonVisualDrawingProperties { Id = 1, Name = "" },
                        new P.NonVisualGroupShapeDrawingProperties(),
                        new P.ApplicationNonVisualDrawingProperties()),
                    new P.GroupShapeProperties(new A.TransformGroup()))),
            new P.ColorMap
            {
                Background1 = A.ColorSchemeIndexValues.Light1,
                Text1 = A.ColorSchemeIndexValues.Dark1,
                Background2 = A.ColorSchemeIndexValues.Light2,
                Text2 = A.ColorSchemeIndexValues.Dark2,
                Accent1 = A.ColorSchemeIndexValues.Accent1,
                Accent2 = A.ColorSchemeIndexValues.Accent2,
                Accent3 = A.ColorSchemeIndexValues.Accent3,
                Accent4 = A.ColorSchemeIndexValues.Accent4,
                Accent5 = A.ColorSchemeIndexValues.Accent5,
                Accent6 = A.ColorSchemeIndexValues.Accent6,
                Hyperlink = A.ColorSchemeIndexValues.Hyperlink,
                FollowedHyperlink = A.ColorSchemeIndexValues.FollowedHyperlink,
            },
            new P.SlideLayoutIdList(new P.SlideLayoutId { Id = 2147483649U, RelationshipId = masterPart.GetIdOfPart(layoutPart) }));

        return masterPart;
    }
}
