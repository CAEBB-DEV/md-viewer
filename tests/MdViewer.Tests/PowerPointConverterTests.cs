using System;
using System.Collections.Generic;
using System.IO;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using MdViewer.Conversion;
using Xunit;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace MdViewer.Tests;

public sealed class PowerPointConverterTests
{
    [Fact]
    public void PptxConverter_ExtractsTitleBulletsTableAndNotes_SkipsEmptySlides()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("deck.pptx");
        CreateSamplePptx(path);

        var warnings = new List<string>();
        var mdWithNotes = MarkdownCleaner.Clean(
            PptxConverter.Convert(path, new ConversionOptions { IncludeSlideNotes = true }, warnings),
            new ConversionOptions());

        Assert.Empty(warnings);
        Assert.Contains("## Diapositiva 1: Resumen Ejecutivo", mdWithNotes);
        Assert.Contains("- Punto **clave**", mdWithNotes);
        Assert.Contains("  - Subpunto", mdWithNotes);
        Assert.Contains("|Área|Meta|\n|---|---|\n|IA|95%|", mdWithNotes);
        Assert.Contains("> **Notas:** Explicar métricas del Q4.", mdWithNotes);
        Assert.DoesNotContain("Diapositiva 2", mdWithNotes);
        Assert.DoesNotContain("Pie corporativo", mdWithNotes);

        var mdNoNotes = MarkdownCleaner.Clean(
            PptxConverter.Convert(path, new ConversionOptions { IncludeSlideNotes = false }, warnings),
            new ConversionOptions());
        Assert.DoesNotContain("Notas:", mdNoNotes);
    }

    [Fact]
    public void PptConverter_HandlesRenamedPptxAndRejectsInvalidBytes()
    {
        using var tmp = new TempDir();

        var pptxAsPpt = tmp.FilePath("renombrado.ppt");
        CreateSamplePptx(pptxAsPpt);
        var warnings = new List<string>();
        var md = PptConverter.Convert(pptxAsPpt, new ConversionOptions(), warnings);
        Assert.Contains("Resumen Ejecutivo", md);

        var ppsxPath = tmp.FilePath("presentacion.ppsx");
        CreateSamplePptx(ppsxPath);
        var mdPpsx = PptxConverter.Convert(ppsxPath, new ConversionOptions(), warnings);
        Assert.Contains("Resumen Ejecutivo", mdPpsx);

        var ppsRenamed = tmp.FilePath("presentacion.pps");
        CreateSamplePptx(ppsRenamed);
        var mdPps = PptConverter.Convert(ppsRenamed, new ConversionOptions(), warnings);
        Assert.Contains("Resumen Ejecutivo", mdPps);

        var invalidPpt = tmp.FilePath("invalido.ppt");
        File.WriteAllBytes(invalidPpt, [0x10, 0x20, 0x30, 0x40]);
        var ex = Assert.Throws<InvalidOperationException>(() => PptConverter.Convert(invalidPpt, new ConversionOptions(), warnings));
        Assert.Contains("cabecera válida", ex.Message);
    }

    static void CreateSamplePptx(string path)
    {
        using var doc = PresentationDocument.Create(path, PresentationDocumentType.Presentation);
        var presPart = doc.AddPresentationPart();
        presPart.Presentation = new P.Presentation(new P.SlideIdList());

        // Diapositiva 1 con título, viñetas, tabla, pie y notas
        var slide1Part = presPart.AddNewPart<SlidePart>("rId1");
        slide1Part.Slide = new P.Slide(
            new P.CommonSlideData(
                new P.ShapeTree(
                    new P.NonVisualGroupShapeProperties(
                        new P.NonVisualDrawingProperties { Id = 1, Name = "" },
                        new P.NonVisualGroupShapeDrawingProperties(),
                        new P.ApplicationNonVisualDrawingProperties()),
                    new P.GroupShapeProperties(),
                    MakePlaceholderShape(2, "Título", P.PlaceholderValues.Title,
                        new A.Paragraph(new A.Run(new A.Text("Resumen Ejecutivo")))),
                    MakePlaceholderShape(3, "Contenido", P.PlaceholderValues.Body,
                        new A.Paragraph(
                            new A.ParagraphProperties(new A.CharacterBullet { Char = "•" }) { Level = 0 },
                            new A.Run(new A.Text("Punto ")),
                            new A.Run(new A.RunProperties { Bold = true }, new A.Text("clave"))),
                        new A.Paragraph(
                            new A.ParagraphProperties(new A.CharacterBullet { Char = "•" }) { Level = 1 },
                            new A.Run(new A.Text("Subpunto")))),
                    MakePlaceholderShape(4, "Pie", P.PlaceholderValues.Footer,
                        new A.Paragraph(new A.Run(new A.Text("Pie corporativo")))),
                    new P.GraphicFrame(
                        new P.NonVisualGraphicFrameProperties(
                            new P.NonVisualDrawingProperties { Id = 5, Name = "Tabla" },
                            new P.NonVisualGraphicFrameDrawingProperties(),
                            new P.ApplicationNonVisualDrawingProperties()),
                        new P.Transform(),
                        new A.Graphic(new A.GraphicData(
                            new A.Table(
                                new A.TableRow(
                                    MakeTableCell("Área"),
                                    MakeTableCell("Meta")),
                                new A.TableRow(
                                    MakeTableCell("IA"),
                                    MakeTableCell("95%"))))
                        { Uri = "http://schemas.openxmlformats.org/drawingml/2006/table" }))
                )
            )
        );

        var notesPart = slide1Part.AddNewPart<NotesSlidePart>("rIdNotes1");
        notesPart.NotesSlide = new P.NotesSlide(
            new P.CommonSlideData(
                new P.ShapeTree(
                    new P.NonVisualGroupShapeProperties(
                        new P.NonVisualDrawingProperties { Id = 1, Name = "" },
                        new P.NonVisualGroupShapeDrawingProperties(),
                        new P.ApplicationNonVisualDrawingProperties()),
                    new P.GroupShapeProperties(),
                    MakePlaceholderShape(2, "Notas", P.PlaceholderValues.Body,
                        new A.Paragraph(new A.Run(new A.Text("Explicar métricas del Q4."))))
                )
            )
        );

        // Diapositiva 2 vacía (debe omitirse en modo compacto)
        var slide2Part = presPart.AddNewPart<SlidePart>("rId2");
        slide2Part.Slide = new P.Slide(
            new P.CommonSlideData(
                new P.ShapeTree(
                    new P.NonVisualGroupShapeProperties(
                        new P.NonVisualDrawingProperties { Id = 1, Name = "" },
                        new P.NonVisualGroupShapeDrawingProperties(),
                        new P.ApplicationNonVisualDrawingProperties()),
                    new P.GroupShapeProperties(),
                    MakePlaceholderShape(2, "Número", P.PlaceholderValues.SlideNumber,
                        new A.Paragraph(new A.Run(new A.Text("2"))))
                )
            )
        );

        presPart.Presentation.SlideIdList!.Append(
            new P.SlideId { Id = 256, RelationshipId = "rId1" },
            new P.SlideId { Id = 257, RelationshipId = "rId2" }
        );
    }

    static P.Shape MakePlaceholderShape(uint id, string name, P.PlaceholderValues type, params A.Paragraph[] paragraphs)
    {
        var textBody = new P.TextBody(new A.BodyProperties(), new A.ListStyle());
        foreach (var p in paragraphs) textBody.Append(p);

        return new P.Shape(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = name },
                new P.NonVisualShapeDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties(new P.PlaceholderShape { Type = type })),
            new P.ShapeProperties(),
            textBody);
    }

    static A.TableCell MakeTableCell(string text) =>
        new(
            new A.TextBody(
                new A.BodyProperties(),
                new A.ListStyle(),
                new A.Paragraph(new A.Run(new A.Text(text)))),
            new A.TableCellProperties());
}
