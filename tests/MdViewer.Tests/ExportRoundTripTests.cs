using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MdViewer.Conversion;
using MdViewer.Export;
using MdViewer.ViewModels;
using Xunit;

namespace MdViewer.Tests;

public sealed class ExportRoundTripTests
{
    const string RichMarkdown = """
        # Informe Técnico

        Este documento describe **métricas clave** y *resultados* con [enlace](https://example.com).

        - Primer requisito
        - Segundo requisito
          1. Subpaso uno
          2. Subpaso dos

        > Nota importante del proyecto.

        > **Notas:** Comentar los datos del trimestre.

        ```csharp
        var total = 42;
        ```

        ## Resumen de Ventas

        |Producto|Cantidad|
        |---|---|
        |Teclado|15|
        |Monitor|8|
        """;

    [Theory]
    [InlineData(ExportFormatId.Pdf, "pdf")]
    [InlineData(ExportFormatId.Docx, "docx")]
    [InlineData(ExportFormatId.Odt, "odt")]
    [InlineData(ExportFormatId.Rtf, "rtf")]
    [InlineData(ExportFormatId.Html, "html")]
    [InlineData(ExportFormatId.Pptx, "pptx")]
    [InlineData(ExportFormatId.Ppsx, "ppsx")]
    [InlineData(ExportFormatId.Odp, "odp")]
    [InlineData(ExportFormatId.Xlsx, "xlsx")]
    [InlineData(ExportFormatId.Ods, "ods")]
    [InlineData(ExportFormatId.Csv, "csv")]
    [InlineData(ExportFormatId.Json, "json")]
    [InlineData(ExportFormatId.Xml, "xml")]
    public async Task ExportAsync_All13Formats_RoundTripCleanlyThroughConverter(ExportFormatId format, string ext)
    {
        using var tmp = new TempDir();
        var outPath = tmp.FilePath($"salida.{ext}");

        await DocumentExporterService.ExportAsync(
            RichMarkdown,
            outPath,
            format,
            new ExportOptions { Title = "Informe Técnico" });

        Assert.True(File.Exists(outPath));
        Assert.True(new FileInfo(outPath).Length > 0);

        var reimported = await DocumentConverterService.ConvertAsync(outPath);
        Assert.False(string.IsNullOrWhiteSpace(reimported.Markdown));

        // Todos los formatos deben conservar la tabla de datos clave tras el round-trip
        Assert.Contains("Teclado", reimported.Markdown);
        Assert.Contains("15", reimported.Markdown);

        if (format is not ExportFormatId.Xlsx and not ExportFormatId.Ods and not ExportFormatId.Csv)
        {
            Assert.Contains("Informe Técnico", reimported.Markdown);
        }
    }

    [Fact]
    public async Task ExportAsync_PdfDarkThemeAndLongCodeBlock_ProducesValidPdf()
    {
        using var tmp = new TempDir();
        var outPath = tmp.FilePath("oscuro.pdf");
        var longCode = string.Join('\n', System.Linq.Enumerable.Range(1, 90).Select(i => $"Console.WriteLine(\"Línea {i}\");"));
        var md = $"# Prueba Oscura\n\n```csharp\n{longCode}\n```";

        await DocumentExporterService.ExportAsync(md, outPath, ExportFormatId.Pdf, new ExportOptions { DarkTheme = true });

        var reimported = await DocumentConverterService.ConvertAsync(outPath);
        Assert.Contains("Prueba Oscura", reimported.Markdown);
        Assert.Contains("Línea 1", reimported.Markdown);
        Assert.Contains("Línea 90", reimported.Markdown);
    }

    [Fact]
    public async Task ExportAsync_TableLessMarkdownToXlsxAndCsvWithSemicolon_FallsBackToStructuredRows()
    {
        using var tmp = new TempDir();
        var xlsxPath = tmp.FilePath("sin_tablas.xlsx");
        var csvPath = tmp.FilePath("sin_tablas.csv");
        var md = "# Capítulo 1\n\nTexto explicativo.\n\n- Punto A";

        await DocumentExporterService.ExportAsync(md, xlsxPath, ExportFormatId.Xlsx);
        await DocumentExporterService.ExportAsync(md, csvPath, ExportFormatId.Csv, new ExportOptions { CsvSeparator = ';' });

        var fromXlsx = await DocumentConverterService.ConvertAsync(xlsxPath);
        Assert.Contains("## Contenido", fromXlsx.Markdown);
        Assert.Contains("Texto explicativo.", fromXlsx.Markdown);

        var rawCsv = await File.ReadAllTextAsync(csvPath);
        Assert.Contains("Sección;Tipo;Contenido", rawCsv);
        Assert.Contains("Capítulo 1;Párrafo;Texto explicativo.", rawCsv);
    }

    [Fact]
    public async Task ExportAsync_SlideSplitBySeparator_CreatesSeparateSlides()
    {
        using var tmp = new TempDir();
        var pptxPath = tmp.FilePath("separador.pptx");
        var md = "# Uno\n\nTexto 1\n\n---\n\n# Dos\n\nTexto 2\n\n> **Notas:** Hablar del punto 2.";

        await DocumentExporterService.ExportAsync(
            md,
            pptxPath,
            ExportFormatId.Pptx,
            new ExportOptions { SlideSplitMode = SlideSplitMode.BySeparator });

        var reimported = await DocumentConverterService.ConvertAsync(pptxPath);
        Assert.Contains("## Diapositiva 1: Uno", reimported.Markdown);
        Assert.Contains("## Diapositiva 2: Dos", reimported.Markdown);
        Assert.Contains("> **Notas:** Hablar del punto 2.", reimported.Markdown);
    }

    [Fact]
    public void MainViewModel_IsExportOpen_RequiresOpenDocumentAndTogglesMutuallyWithConverter()
    {
        var vm = new MainViewModel();
        Assert.False(vm.HasDocument);

        // Sin documento abierto no permite abrir Exportar
        vm.IsExportOpen = true;
        Assert.False(vm.IsExportOpen);

        vm.OpenGeneratedDocument("nota.md", "# Hola");
        Assert.True(vm.HasDocument);

        vm.IsExportOpen = true;
        Assert.True(vm.IsExportOpen);
        Assert.False(vm.IsConverterOpen);

        vm.IsConverterOpen = true;
        Assert.True(vm.IsConverterOpen);
        Assert.False(vm.IsExportOpen);
    }

    [Fact]
    public void ExportViewModel_DefaultsPrepareAndBuildOutputPath_WorkProperly()
    {
        using var tmp = new TempDir();
        var vm = new ExportViewModel();

        Assert.True(vm.OpenAfterExport);
        Assert.Equal(".pdf", vm.ExtensionSuffix);
        Assert.False(vm.CanExport);

        vm.PrepareForDocument(tmp.Path, "informe_final.md");
        Assert.Equal(tmp.Path, vm.OutputDirectory);
        Assert.Equal("informe_final", vm.OutputFileName);
        Assert.True(vm.CanExport);

        vm.SelectedFormat = ExportFormatId.Docx;
        Assert.Equal(".docx", vm.ExtensionSuffix);

        // Si el usuario escribe la extensión por accidente, no se duplica
        vm.OutputFileName = "mi_archivo.docx";
        Assert.True(vm.TryBuildOutputPath(out var builtPath, out var error));
        Assert.Null(error);
        Assert.Equal(tmp.FilePath("mi_archivo.docx"), builtPath);

        // Nombres inválidos o vacíos se rechazan con mensaje claro
        vm.OutputFileName = "sub/carpeta";
        Assert.False(vm.TryBuildOutputPath(out _, out var badCharError));
        Assert.NotNull(badCharError);

        vm.OutputFileName = "";
        Assert.False(vm.CanExport);
    }

    [Fact]
    public async Task ExportViewModel_ExportAsync_WritesFileAndCompletesProgress()
    {
        using var tmp = new TempDir();
        var vm = new ExportViewModel
        {
            SelectedFormat = ExportFormatId.Html,
            OutputDirectory = tmp.Path,
            OutputFileName = "salida_prueba",
        };

        var ok = await vm.ExportAsync("# Título\n\nContenido de prueba.", "Salida");

        Assert.True(ok);
        Assert.False(vm.IsError);
        Assert.Equal(100, vm.ProgressValue);
        var expected = tmp.FilePath("salida_prueba.html");
        Assert.Equal(expected, vm.LastExportedPath);
        Assert.True(File.Exists(expected));
    }
}
