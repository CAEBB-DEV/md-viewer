using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using MdViewer.Conversion;
using Xunit;

namespace MdViewer.Tests;

public sealed class PdfConverterTests
{
    [Fact]
    public void PdfConverter_DetectsHeadingsStripsRepeatedHeadersFootersAndJoinsHyphens()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("reporte.pdf");

        var page1 = """
            BT
            /F1 9 Tf 50 760 Td (Empresa Confidencial) Tj
            /F2 20 Tf 0 -60 Td (Arquitectura General) Tj
            /F1 11 Tf 0 -35 Td (Este documento describe la implementa-) Tj
            0 -16 Td (cion del sistema actual.) Tj
            /F1 11 Tf 0 -24 Td (- Primer requisito clave) Tj
            /F1 9 Tf 0 -570 Td (Pagina 1 de 2) Tj
            ET
            """;

        var page2 = """
            BT
            /F1 9 Tf 50 760 Td (Empresa Confidencial) Tj
            /F2 15 Tf 0 -60 Td (Detalles Tecnicos) Tj
            /F1 11 Tf 0 -35 Td (El consumo de tokens se reduce bastante.) Tj
            /F1 9 Tf 0 -590 Td (Pagina 2 de 2) Tj
            ET
            """;

        WriteSimplePdf(path, [page1, page2]);

        var warnings = new List<string>();
        var md = MarkdownCleaner.Clean(PdfConverter.Convert(path, new ConversionOptions(), warnings), new ConversionOptions());

        Assert.Empty(warnings);
        Assert.Contains("# Arquitectura General", md);
        Assert.Contains("## Detalles Tecnicos", md);
        Assert.Contains("implementacion del sistema actual.", md);
        Assert.Contains("- Primer requisito clave", md);
        Assert.DoesNotContain("Empresa Confidencial", md);
        Assert.DoesNotContain("Pagina 1 de 2", md);
        Assert.DoesNotContain("Pagina 2 de 2", md);
    }

    [Fact]
    public void PdfConverter_WarnsWhenPdfHasNoSelectableText()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("vacio.pdf");
        WriteSimplePdf(path, [""]);

        var warnings = new List<string>();
        var md = PdfConverter.Convert(path, new ConversionOptions(), warnings);

        Assert.Equal(string.Empty, md);
        Assert.Single(warnings);
        Assert.Contains("no contiene texto seleccionable", warnings[0]);
    }

    // Construye un PDF 1.4 válido en disco con fuentes estándar Helvetica (/F1) y Helvetica-Bold (/F2)
    static void WriteSimplePdf(string path, IReadOnlyList<string> pageStreams)
    {
        var objects = new List<string>();

        // 1: Catalog, 2: Pages, 3: Helvetica, 4: Helvetica-Bold
        objects.Add("<< /Type /Catalog /Pages 2 0 R >>");

        var pageObjectNumbers = new List<int>();
        var nextObj = 5;
        for (var i = 0; i < pageStreams.Count; i++)
        {
            pageObjectNumbers.Add(nextObj);
            nextObj += 2;
        }

        var kids = string.Join(' ', pageObjectNumbers.ConvertAll(n => $"{n} 0 R"));
        objects.Add($"<< /Type /Pages /Kids [{kids}] /Count {pageStreams.Count} >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>");

        for (var i = 0; i < pageStreams.Count; i++)
        {
            var pageObj = pageObjectNumbers[i];
            var contentObj = pageObj + 1;
            var stream = pageStreams[i].Replace("\r\n", "\n", StringComparison.Ordinal);
            var streamByteCount = Encoding.ASCII.GetByteCount(stream);

            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {contentObj} 0 R >>");
            objects.Add($"<< /Length {streamByteCount} >>\nstream\n{stream}\nendstream");
        }

        using var ms = new MemoryStream();
        void WriteAscii(string s)
        {
            var bytes = Encoding.ASCII.GetBytes(s);
            ms.Write(bytes, 0, bytes.Length);
        }

        WriteAscii("%PDF-1.4\n");
        var offsets = new List<long>(objects.Count);

        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            WriteAscii($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var xrefPos = ms.Position;
        WriteAscii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets)
        {
            WriteAscii(off.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        }

        WriteAscii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        File.WriteAllBytes(path, ms.ToArray());
    }
}
