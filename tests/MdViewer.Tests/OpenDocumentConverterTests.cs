using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using MdViewer.Conversion;
using Xunit;

namespace MdViewer.Tests;

public sealed class OpenDocumentConverterTests
{
    [Fact]
    public async Task Odt_ExtractsHeadingsListsLinksAndTables()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("doc.odt");

        var contentXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <office:document-content
                xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
                xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                xmlns:xlink="http://www.w3.org/1999/xlink">
              <office:body>
                <office:text>
                  <text:h text:outline-level="1">Informe ODT</text:h>
                  <text:p>Visita <text:a xlink:href="https://example.com">este enlace</text:a> ahora.</text:p>
                  <text:list>
                    <text:list-item>
                      <text:p>Punto uno</text:p>
                      <text:list>
                        <text:list-item><text:p>Subpunto</text:p></text:list-item>
                      </text:list>
                    </text:list-item>
                  </text:list>
                  <table:table>
                    <table:table-row>
                      <table:table-cell><text:p>Clave</text:p></table:table-cell>
                      <table:table-cell><text:p>Valor</text:p></table:table-cell>
                    </table:table-row>
                    <table:table-row>
                      <table:table-cell><text:p>Estado</text:p></table:table-cell>
                      <table:table-cell><text:p>Activo</text:p></table:table-cell>
                    </table:table-row>
                  </table:table>
                </office:text>
              </office:body>
            </office:document-content>
            """;

        WriteOdfZip(path, contentXml);
        var result = await DocumentConverterService.ConvertAsync(path);

        Assert.Empty(result.Warnings);
        Assert.Contains("# Informe ODT", result.Markdown);
        Assert.Contains("Visita [este enlace](https://example.com) ahora.", result.Markdown);
        Assert.Contains("- Punto uno\n  - Subpunto", result.Markdown);
        Assert.Contains("|Clave|Valor|\n|---|---|\n|Estado|Activo|", result.Markdown);
    }

    [Fact]
    public async Task Ods_IgnoresMassiveLibreOfficeEmptyRepeatedRowsAndCols()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("libro.ods");

        var contentXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <office:document-content
                xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
                xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0">
              <office:body>
                <office:spreadsheet>
                  <table:table table:name="Resumen">
                    <table:table-row>
                      <table:table-cell><text:p>Mes</text:p></table:table-cell>
                      <table:table-cell table:number-columns-repeated="2" />
                      <table:table-cell><text:p>Total</text:p></table:table-cell>
                      <table:table-cell table:number-columns-repeated="16380" />
                    </table:table-row>
                    <table:table-row>
                      <table:table-cell><text:p>Enero</text:p></table:table-cell>
                      <table:table-cell table:number-columns-repeated="2" />
                      <table:table-cell><text:p>150</text:p></table:table-cell>
                    </table:table-row>
                    <table:table-row table:number-rows-repeated="1048500">
                      <table:table-cell table:number-columns-repeated="16384" />
                    </table:table-row>
                  </table:table>
                  <table:table table:name="Vacia">
                    <table:table-row table:number-rows-repeated="100">
                      <table:table-cell />
                    </table:table-row>
                  </table:table>
                </office:spreadsheet>
              </office:body>
            </office:document-content>
            """;

        WriteOdfZip(path, contentXml);
        var result = await DocumentConverterService.ConvertAsync(path);

        Assert.Empty(result.Warnings);
        Assert.Equal("## Resumen\n\n|Mes|Total|\n|---|---|\n|Enero|150|", result.Markdown);
    }

    [Fact]
    public async Task Odp_ExtractsTitleBulletsTableAndNotes_SkipsPlaceholdersAndEmptySlides()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("slides.odp");

        var contentXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <office:document-content
                xmlns:office="urn:oasis:names:tc:opendocument:xmlns:office:1.0"
                xmlns:text="urn:oasis:names:tc:opendocument:xmlns:text:1.0"
                xmlns:table="urn:oasis:names:tc:opendocument:xmlns:table:1.0"
                xmlns:draw="urn:oasis:names:tc:opendocument:xmlns:drawing:1.0"
                xmlns:presentation="urn:oasis:names:tc:opendocument:xmlns:presentation:1.0">
              <office:body>
                <office:presentation>
                  <draw:page draw:name="page1">
                    <draw:frame presentation:class="title">
                      <draw:text-box><text:p>Plan Anual</text:p></draw:text-box>
                    </draw:frame>
                    <draw:frame presentation:class="outline">
                      <draw:text-box>
                        <text:list>
                          <text:list-item><text:p>Meta Q1</text:p></text:list-item>
                        </text:list>
                      </draw:text-box>
                    </draw:frame>
                    <draw:frame presentation:class="footer">
                      <draw:text-box><text:p>Confidencial</text:p></draw:text-box>
                    </draw:frame>
                    <presentation:notes>
                      <draw:frame presentation:class="notes">
                        <draw:text-box><text:p>Comentar presupuesto.</text:p></draw:text-box>
                      </draw:frame>
                    </presentation:notes>
                  </draw:page>
                  <draw:page draw:name="page2">
                    <draw:frame presentation:class="page-number">
                      <draw:text-box><text:p>2</text:p></draw:text-box>
                    </draw:frame>
                  </draw:page>
                </office:presentation>
              </office:body>
            </office:document-content>
            """;

        WriteOdfZip(path, contentXml);
        var withNotes = await DocumentConverterService.ConvertAsync(path, new ConversionOptions { IncludeSlideNotes = true });

        Assert.Contains("## Diapositiva 1: Plan Anual", withNotes.Markdown);
        Assert.Contains("- Meta Q1", withNotes.Markdown);
        Assert.Contains("> **Notas:** Comentar presupuesto.", withNotes.Markdown);
        Assert.DoesNotContain("Confidencial", withNotes.Markdown);
        Assert.DoesNotContain("Diapositiva 2", withNotes.Markdown);

        var withoutNotes = await DocumentConverterService.ConvertAsync(path, new ConversionOptions { IncludeSlideNotes = false });
        Assert.DoesNotContain("Notas:", withoutNotes.Markdown);
    }

    static void WriteOdfZip(string path, string contentXml)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("content.xml");
        using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
        sw.Write(contentXml);
    }
}
