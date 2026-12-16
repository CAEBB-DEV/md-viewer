using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using MdViewer.Conversion;
using Xunit;

namespace MdViewer.Tests;

public sealed class RtfAndHtmlConverterTests
{
    [Fact]
    public async Task Rtf_ExtractsParagraphsAccentsUnicodeAndTables_SkipsHeaders()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("nota.rtf");
        var rtf = @"{\rtf1\ansi{\fonttbl{\f0 Arial;}}{\*\generator LibreOffice}Primera l\'ednea con \u8364?.\par \trowd\intbl Col1\cell Col2\cell\row \trowd\intbl A\cell B\cell\row}";
        File.WriteAllText(path, rtf, Encoding.Latin1);

        var result = await DocumentConverterService.ConvertAsync(path);

        Assert.Empty(result.Warnings);
        Assert.Contains("Primera línea con €.", result.Markdown);
        Assert.Contains("|Col1|Col2|\n|---|---|\n|A|B|", result.Markdown);
        Assert.DoesNotContain("Arial", result.Markdown);
        Assert.DoesNotContain("LibreOffice", result.Markdown);
    }

    [Fact]
    public async Task Html_ConvertsSemanticElementsAndStripsScriptsStylesAndImages()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("pagina.htm");
        var html = """
            <!doctype html>
            <html>
            <head>
              <title>Documento HTML</title>
              <style>body { color: red; }</style>
              <script>alert('xss');</script>
            </head>
            <body>
              <p>Texto con <strong>negrita</strong>, <em>cursiva</em> y <a href="https://example.com">link</a>.</p>
              <img src="data:image/png;base64,AAAA" alt="logo">
              <ul>
                <li>Uno</li>
                <li>Dos<ol><li>Sub</li></ol></li>
              </ul>
              <blockquote><p>Cita importante</p></blockquote>
              <pre><code class="language-csharp">var x = 1;</code></pre>
              <table>
                <tr><th>Item</th><th></th><th>Valor</th></tr>
                <tr><td>CPU</td><td></td><td>99%</td></tr>
              </table>
            </body>
            </html>
            """;
        File.WriteAllText(path, html, Encoding.UTF8);

        var result = await DocumentConverterService.ConvertAsync(path);

        Assert.Empty(result.Warnings);
        Assert.Contains("# Documento HTML", result.Markdown);
        Assert.Contains("Texto con **negrita**, *cursiva* y [link](https://example.com).", result.Markdown);
        Assert.Contains("- Uno\n- Dos\n  1. Sub", result.Markdown);
        Assert.Contains("> Cita importante", result.Markdown);
        Assert.Contains("```csharp\nvar x = 1;\n```", result.Markdown);
        Assert.Contains("|Item|Valor|\n|---|---|\n|CPU|99%|", result.Markdown);
        Assert.DoesNotContain("alert('xss')", result.Markdown);
        Assert.DoesNotContain("color: red", result.Markdown);
        Assert.DoesNotContain("base64", result.Markdown);
        Assert.DoesNotContain("<br", result.Markdown, StringComparison.OrdinalIgnoreCase);
    }
}
