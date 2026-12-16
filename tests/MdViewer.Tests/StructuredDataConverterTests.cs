using System;
using System.IO;
using System.Threading.Tasks;
using MdViewer.Conversion;
using Xunit;

namespace MdViewer.Tests;

public sealed class StructuredDataConverterTests
{
    [Fact]
    public async Task Json_FormatsUniformObjectArraysAsCompactTables()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("datos.json");
        File.WriteAllText(path, """
            {
              "proyecto": "MD Viewer",
              "usuarios": [
                { "id": 1, "nombre": "Ana", "roles": ["admin", "editor"] },
                { "id": 2, "nombre": "Luis", "activo": true }
              ]
            }
            """);

        var result = await DocumentConverterService.ConvertAsync(path);

        Assert.Empty(result.Warnings);
        Assert.Contains("- **proyecto**: MD Viewer", result.Markdown);
        Assert.Contains("## usuarios", result.Markdown);
        Assert.Contains("|id|nombre|roles|activo|\n|---|---|---|---|\n|1|Ana|admin, editor||\n|2|Luis||true|", result.Markdown);
    }

    [Fact]
    public async Task Xml_StripsNamespacesAndFormatsRepeatedRecordsAsTable()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("catalogo.xml");
        File.WriteAllText(path, """
            <?xml version="1.0" encoding="utf-8"?>
            <catalogo xmlns="https://example.com/ns" version="2">
              <producto sku="A1">
                <nombre>Teclado</nombre>
                <precio>25</precio>
              </producto>
              <producto sku="B2">
                <nombre>Ratón</nombre>
                <precio>15</precio>
              </producto>
            </catalogo>
            """);

        var result = await DocumentConverterService.ConvertAsync(path);

        Assert.Empty(result.Warnings);
        Assert.Contains("# catalogo", result.Markdown);
        Assert.Contains("- **@version**: 2", result.Markdown);
        Assert.Contains("|@sku|nombre|precio|\n|---|---|---|\n|A1|Teclado|25|\n|B2|Ratón|15|", result.Markdown);
        Assert.DoesNotContain("https://example.com/ns", result.Markdown);
    }

    [Fact]
    public async Task JsonAndXml_ThrowClearSpanishErrorOnMalformedInput()
    {
        using var tmp = new TempDir();
        var badJson = tmp.FilePath("roto.json");
        var badXml = tmp.FilePath("roto.xml");
        File.WriteAllText(badJson, "{ invalido");
        File.WriteAllText(badXml, "<sinCierre>");

        var jsonEx = await Assert.ThrowsAsync<InvalidOperationException>(() => DocumentConverterService.ConvertAsync(badJson));
        var xmlEx = await Assert.ThrowsAsync<InvalidOperationException>(() => DocumentConverterService.ConvertAsync(badXml));

        Assert.Contains("JSON", jsonEx.Message);
        Assert.Contains("XML", xmlEx.Message);
    }
}
