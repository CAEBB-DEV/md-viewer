using System;
using System.Collections.Generic;
using System.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace MdViewer.Export;

/// <summary>
/// Exporta el modelo Markdown a Word (.docx) con estilos reales de títulos, listas, enlaces, citas, código y tablas.
/// </summary>
internal static class DocxExporter
{
    public static void Export(IReadOnlyList<MdBlock> blocks, string outputPath)
    {
        using var doc = WordprocessingDocument.Create(outputPath, WordprocessingDocumentType.Document);
        var mainPart = doc.AddMainDocumentPart();
        mainPart.Document = new Document(new Body());

        AddStyles(mainPart);
        AddNumbering(mainPart);

        var body = mainPart.Document.Body!;
        var hyperlinks = new Dictionary<string, string>(StringComparer.Ordinal);
        AppendBlocks(blocks, body, mainPart, hyperlinks, indentTwips: 0);
    }

    static void AddStyles(MainDocumentPart mainPart)
    {
        var stylesPart = mainPart.AddNewPart<StyleDefinitionsPart>();
        var styles = new Styles(
            new Style(
                new StyleName { Val = "Normal" },
                new PrimaryStyle(),
                new StyleRunProperties(
                    new RunFonts { Ascii = "Segoe UI", HighAnsi = "Segoe UI" },
                    new FontSize { Val = "22" }))
            { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true },
            new Style(
                new StyleName { Val = "Quote" },
                new BasedOn { Val = "Normal" },
                new StyleParagraphProperties(
                    new Indentation { Left = "420" },
                    new ParagraphBorders(new LeftBorder { Val = BorderValues.Single, Size = 18, Space = 8, Color = "D0D7DE" })),
                new StyleRunProperties(new Color { Val = "59636E" }))
            { Type = StyleValues.Paragraph, StyleId = "Quote" },
            new Style(
                new StyleName { Val = "Code" },
                new BasedOn { Val = "Normal" },
                new StyleParagraphProperties(
                    new Shading { Val = ShadingPatternValues.Clear, Fill = "F6F8FA" },
                    new SpacingBetweenLines { Before = "80", After = "120" }),
                new StyleRunProperties(
                    new RunFonts { Ascii = "Consolas", HighAnsi = "Consolas" },
                    new FontSize { Val = "19" }))
            { Type = StyleValues.Paragraph, StyleId = "Code" }
        );

        int[] headingSizes = [36, 30, 26, 23, 21, 20];
        for (var level = 1; level <= 6; level++)
        {
            styles.Append(new Style(
                new StyleName { Val = $"heading {level}" },
                new BasedOn { Val = "Normal" },
                new NextParagraphStyle { Val = "Normal" },
                new PrimaryStyle(),
                new StyleParagraphProperties(
                    new KeepNext(),
                    new OutlineLevel { Val = level - 1 },
                    new SpacingBetweenLines { Before = "200", After = "100" }),
                new StyleRunProperties(
                    new Bold(),
                    new FontSize { Val = headingSizes[level - 1].ToString() }))
            { Type = StyleValues.Paragraph, StyleId = $"Heading{level}" });
        }

        stylesPart.Styles = styles;
    }

    static void AddNumbering(MainDocumentPart mainPart)
    {
        var numPart = mainPart.AddNewPart<NumberingDefinitionsPart>();
        var bulletAbs = new AbstractNum { AbstractNumberId = 1 };
        var decimalAbs = new AbstractNum { AbstractNumberId = 2 };

        for (var lvl = 0; lvl < 6; lvl++)
        {
            var indent = ((lvl + 1) * 360).ToString();
            bulletAbs.Append(new Level(
                new NumberingFormat { Val = NumberFormatValues.Bullet },
                new LevelText { Val = lvl % 2 == 0 ? "•" : "◦" },
                new PreviousParagraphProperties(new Indentation { Left = indent, Hanging = "260" }))
            { LevelIndex = lvl });

            decimalAbs.Append(new Level(
                new StartNumberingValue { Val = 1 },
                new NumberingFormat { Val = NumberFormatValues.Decimal },
                new LevelText { Val = $"%{lvl + 1}." },
                new PreviousParagraphProperties(new Indentation { Left = indent, Hanging = "260" }))
            { LevelIndex = lvl });
        }

        numPart.Numbering = new Numbering(
            bulletAbs,
            decimalAbs,
            new NumberingInstance(new AbstractNumId { Val = 1 }) { NumberID = 1 },
            new NumberingInstance(new AbstractNumId { Val = 2 }) { NumberID = 2 });
    }

    static void AppendBlocks(
        IReadOnlyList<MdBlock> blocks,
        OpenXmlElement container,
        MainDocumentPart mainPart,
        Dictionary<string, string> hyperlinks,
        int indentTwips)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MdHeading h:
                    var hPara = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = $"Heading{h.Level}" }));
                    AppendInlines(hPara, h.Inlines, mainPart, hyperlinks, forceBold: false, forceMuted: false);
                    container.Append(hPara);
                    break;

                case MdParagraph p:
                    var pProps = new ParagraphProperties(new SpacingBetweenLines { After = "140" });
                    if (indentTwips > 0) pProps.Append(new Indentation { Left = indentTwips.ToString() });
                    var para = new Paragraph(pProps);
                    AppendInlines(para, p.Inlines, mainPart, hyperlinks, forceBold: false, forceMuted: false);
                    container.Append(para);
                    break;

                case MdList list:
                    AppendList(list, container, mainPart, hyperlinks, level: 0);
                    break;

                case MdQuote quote:
                    foreach (var qb in quote.Blocks)
                    {
                        if (qb is MdParagraph qp)
                        {
                            var qPara = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Quote" }));
                            AppendInlines(qPara, qp.Inlines, mainPart, hyperlinks, forceBold: false, forceMuted: true);
                            container.Append(qPara);
                        }
                        else
                        {
                            AppendBlocks([qb], container, mainPart, hyperlinks, indentTwips + 420);
                        }
                    }
                    break;

                case MdCodeBlock code:
                    var codePara = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Code" }));
                    var firstLine = true;
                    foreach (var line in code.Code.AsSpan().EnumerateLines())
                    {
                        if (!firstLine) codePara.Append(new Run(new Break()));
                        firstLine = false;
                        codePara.Append(new Run(new Text(line.ToString()) { Space = SpaceProcessingModeValues.Preserve }));
                    }
                    container.Append(codePara);
                    break;

                case MdTable table:
                    container.Append(BuildTable(table, mainPart, hyperlinks));
                    break;

                case MdThematicBreak:
                    container.Append(new Paragraph(new ParagraphProperties(
                        new ParagraphBorders(new BottomBorder { Val = BorderValues.Single, Size = 6, Space = 1, Color = "D0D7DE" }))));
                    break;
            }
        }
    }

    static void AppendList(
        MdList list,
        OpenXmlElement container,
        MainDocumentPart mainPart,
        Dictionary<string, string> hyperlinks,
        int level)
    {
        var numId = list.IsOrdered ? 2 : 1;
        var clampedLevel = Math.Clamp(level, 0, 5);

        foreach (var item in list.Items)
        {
            if (item.PrimaryInlines.Count > 0)
            {
                var para = new Paragraph(new ParagraphProperties(
                    new NumberingProperties(
                        new NumberingLevelReference { Val = clampedLevel },
                        new NumberingId { Val = numId }),
                    new SpacingBetweenLines { After = "60" }));
                AppendInlines(para, item.PrimaryInlines, mainPart, hyperlinks, forceBold: false, forceMuted: false);
                container.Append(para);
            }

            foreach (var sub in item.Blocks)
            {
                if (sub is MdList nested)
                {
                    AppendList(nested, container, mainPart, hyperlinks, level + 1);
                }
                else if (sub is not MdParagraph)
                {
                    AppendBlocks([sub], container, mainPart, hyperlinks, (clampedLevel + 1) * 360);
                }
            }
        }
    }

    static void AppendInlines(
        Paragraph para,
        IReadOnlyList<MdInline> inlines,
        MainDocumentPart mainPart,
        Dictionary<string, string> hyperlinks,
        bool forceBold,
        bool forceMuted)
    {
        foreach (var inline in inlines)
        {
            var run = BuildRun(inline, forceBold, forceMuted);
            if (!string.IsNullOrWhiteSpace(inline.LinkUrl) && Uri.TryCreate(inline.LinkUrl, UriKind.Absolute, out var uri))
            {
                if (!hyperlinks.TryGetValue(inline.LinkUrl, out var relId))
                {
                    relId = mainPart.AddHyperlinkRelationship(uri, true).Id;
                    hyperlinks[inline.LinkUrl] = relId;
                }
                para.Append(new Hyperlink(run) { Id = relId });
            }
            else
            {
                para.Append(run);
            }
        }
    }

    static Run BuildRun(MdInline inline, bool forceBold, bool forceMuted)
    {
        var rPr = new RunProperties();
        if (forceBold || inline.Bold) rPr.Append(new Bold());
        if (inline.Italic) rPr.Append(new Italic());
        if (inline.Strike) rPr.Append(new Strike());
        if (inline.Code)
        {
            rPr.Append(new RunFonts { Ascii = "Consolas", HighAnsi = "Consolas" });
            rPr.Append(new Shading { Val = ShadingPatternValues.Clear, Fill = "EFF1F3" });
        }
        if (!string.IsNullOrWhiteSpace(inline.LinkUrl))
        {
            rPr.Append(new Color { Val = "0969DA" });
            rPr.Append(new Underline { Val = UnderlineValues.Single });
        }
        else if (forceMuted)
        {
            rPr.Append(new Color { Val = "59636E" });
        }

        var run = new Run(rPr);
        if (!inline.Text.Contains('\n'))
        {
            run.Append(new Text(inline.Text) { Space = SpaceProcessingModeValues.Preserve });
        }
        else
        {
            var first = true;
            foreach (var part in inline.Text.AsSpan().EnumerateLines())
            {
                if (!first) run.Append(new Break());
                first = false;
                run.Append(new Text(part.ToString()) { Space = SpaceProcessingModeValues.Preserve });
            }
        }
        return run;
    }

    static Table BuildTable(MdTable model, MainDocumentPart mainPart, Dictionary<string, string> hyperlinks)
    {
        var table = new Table(new TableProperties(
            new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
            new TableBorders(
                new TopBorder { Val = BorderValues.Single, Size = 4, Color = "D0D7DE" },
                new BottomBorder { Val = BorderValues.Single, Size = 4, Color = "D0D7DE" },
                new LeftBorder { Val = BorderValues.Single, Size = 4, Color = "D0D7DE" },
                new RightBorder { Val = BorderValues.Single, Size = 4, Color = "D0D7DE" },
                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "D0D7DE" },
                new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "D0D7DE" })));

        var colCount = model.Rows.Max(r => r.Count);
        for (var r = 0; r < model.Rows.Count; r++)
        {
            var isHeader = model.HasHeader && r == 0;
            var tr = new TableRow();
            if (isHeader) tr.Append(new TableRowProperties(new TableHeader()));

            for (var c = 0; c < colCount; c++)
            {
                var cellInlines = c < model.Rows[r].Count ? model.Rows[r][c] : [];
                var tcProps = new TableCellProperties(new TableCellMargin(
                    new TopMargin { Width = "80", Type = TableWidthUnitValues.Dxa },
                    new BottomMargin { Width = "80", Type = TableWidthUnitValues.Dxa },
                    new LeftMargin { Width = "120", Type = TableWidthUnitValues.Dxa },
                    new RightMargin { Width = "120", Type = TableWidthUnitValues.Dxa }));
                if (isHeader) tcProps.Append(new Shading { Val = ShadingPatternValues.Clear, Fill = "F6F8FA" });

                var para = new Paragraph(new ParagraphProperties(new SpacingBetweenLines { After = "0" }));
                AppendInlines(para, cellInlines, mainPart, hyperlinks, forceBold: isHeader, forceMuted: false);
                tr.Append(new TableCell(tcProps, para));
            }
            table.Append(tr);
        }

        return table;
    }
}
