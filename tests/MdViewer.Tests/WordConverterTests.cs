using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MdViewer.Conversion;
using Xunit;

namespace MdViewer.Tests;

public sealed class WordConverterTests
{
    [Fact]
    public void DocxConverter_ExtractsHeadingsListsMergedRunsLinksAndCompactTables()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("muestra.docx");
        CreateSampleDocx(path);

        var warnings = new List<string>();
        var md = MarkdownCleaner.Clean(DocxConverter.Convert(path, new ConversionOptions(), warnings), new ConversionOptions());

        Assert.Empty(warnings);
        Assert.Contains("# Informe Principal", md);
        Assert.Contains("## Sección Español", md);
        Assert.Contains("Texto con **negrita seguida** y *cursiva* y [enlace](https://example.com/).", md);
        Assert.DoesNotContain("****", md);
        Assert.DoesNotContain("Texto borrado", md);
        Assert.Contains("- Elemento A", md);
        Assert.Contains("1. Paso uno", md);
        Assert.Contains("|Columna|Dato|\n|---|---|\n|Uno|100|", md);
        Assert.DoesNotContain("<br", md, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DocConverter_HandlesRenamedDocxAndRtfAndRejectsInvalidBytes()
    {
        using var tmp = new TempDir();

        var docxAsDoc = tmp.FilePath("renombrado.doc");
        CreateSampleDocx(docxAsDoc);
        var warnings = new List<string>();
        var fromZip = DocConverter.Convert(docxAsDoc, new ConversionOptions(), warnings);
        Assert.Contains("# Informe Principal", fromZip);

        var rtfAsDoc = tmp.FilePath("texto.doc");
        File.WriteAllText(rtfAsDoc, @"{\rtf1\ansi{\fonttbl{\f0 Arial;}}Hola\par Segunda \'f3n}", Encoding.Latin1);
        var fromRtf = MarkdownCleaner.Clean(DocConverter.Convert(rtfAsDoc, new ConversionOptions(), warnings), new ConversionOptions());
        Assert.Equal("Hola\n\nSegunda ón", fromRtf);

        var invalidDoc = tmp.FilePath("invalido.doc");
        File.WriteAllBytes(invalidDoc, [0x01, 0x02, 0x03, 0x04]);
        var ex = Assert.Throws<InvalidOperationException>(() => DocConverter.Convert(invalidDoc, new ConversionOptions(), warnings));
        Assert.Contains("cabecera válida", ex.Message);
    }

    static void CreateSampleDocx(string path)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var mainPart = doc.AddMainDocumentPart();
        mainPart.Document = new Document(new Body());

        var stylesPart = mainPart.AddNewPart<StyleDefinitionsPart>();
        stylesPart.Styles = new Styles(
            new Style(new StyleName { Val = "heading 1" }) { Type = StyleValues.Paragraph, StyleId = "Heading1" },
            new Style(new StyleName { Val = "Título 2" }) { Type = StyleValues.Paragraph, StyleId = "Ttulo2" }
        );

        var numPart = mainPart.AddNewPart<NumberingDefinitionsPart>();
        numPart.Numbering = new Numbering(
            new AbstractNum(new Level(new NumberingFormat { Val = NumberFormatValues.Bullet }) { LevelIndex = 0 }) { AbstractNumberId = 1 },
            new AbstractNum(new Level(new NumberingFormat { Val = NumberFormatValues.Decimal }) { LevelIndex = 0 }) { AbstractNumberId = 2 },
            new NumberingInstance(new AbstractNumId { Val = 1 }) { NumberID = 10 },
            new NumberingInstance(new AbstractNumId { Val = 2 }) { NumberID = 20 }
        );

        var linkRel = mainPart.AddHyperlinkRelationship(new Uri("https://example.com"), true);
        var body = mainPart.Document.Body!;

        body.Append(
            new Paragraph(
                new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }),
                new Run(new Text("Informe Principal"))
            ),
            new Paragraph(
                new ParagraphProperties(new ParagraphStyleId { Val = "Ttulo2" }),
                new Run(new Text("Sección Español"))
            ),
            new Paragraph(
                new Run(new Text("Texto con ") { Space = SpaceProcessingModeValues.Preserve }),
                new Run(new RunProperties(new Bold()), new Text("negrita ") { Space = SpaceProcessingModeValues.Preserve }),
                new Run(new RunProperties(new Bold()), new Text("seguida")),
                new Run(new Text(" y ") { Space = SpaceProcessingModeValues.Preserve }),
                new Run(new RunProperties(new Italic()), new Text("cursiva")),
                new Run(new Text(" y ") { Space = SpaceProcessingModeValues.Preserve }),
                new Hyperlink(new Run(new Text("enlace"))) { Id = linkRel.Id },
                new Run(new Text(".")),
                new DeletedRun(new Run(new Text("Texto borrado")))
            ),
            new Paragraph(
                new ParagraphProperties(new NumberingProperties(
                    new NumberingLevelReference { Val = 0 },
                    new NumberingId { Val = 10 })),
                new Run(new Text("Elemento A"))
            ),
            new Paragraph(
                new ParagraphProperties(new NumberingProperties(
                    new NumberingLevelReference { Val = 0 },
                    new NumberingId { Val = 20 })),
                new Run(new Text("Paso uno"))
            ),
            new Table(
                new TableRow(
                    new TableCell(new Paragraph(new Run(new Text("Columna")))),
                    new TableCell(new Paragraph(new Run(new Text("")))),
                    new TableCell(new Paragraph(new Run(new Text("Dato"))))
                ),
                new TableRow(
                    new TableCell(new Paragraph(new Run(new Text("")))),
                    new TableCell(new Paragraph(new Run(new Text("")))),
                    new TableCell(new Paragraph(new Run(new Text(""))))
                ),
                new TableRow(
                    new TableCell(new Paragraph(new Run(new Text("Uno")))),
                    new TableCell(new Paragraph(new Run(new Text("")))),
                    new TableCell(new Paragraph(new Run(new Text("100"))))
                )
            )
        );
    }
}
