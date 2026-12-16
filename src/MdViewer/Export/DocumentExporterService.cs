using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace MdViewer.Export;

/// <summary>
/// Fachada única para exportar un documento Markdown abierto a 13 formatos distintos.
/// </summary>
public static class DocumentExporterService
{
    public static readonly IReadOnlyList<ExportFormatInfo> Formats =
    [
        new(ExportFormatId.Pdf, "pdf", "PDF", "Documentos", "Documento PDF vectorial paginado con estilos y tablas.", "Documento PDF"),
        new(ExportFormatId.Docx, "docx", "DOCX", "Documentos", "Documento Microsoft Word editable con estilos y tablas.", "Documento Word"),
        new(ExportFormatId.Odt, "odt", "ODT", "Documentos", "Documento de texto OpenDocument (LibreOffice Writer).", "Documento OpenDocument"),
        new(ExportFormatId.Rtf, "rtf", "RTF", "Documentos", "Texto enriquecido compatible con cualquier procesador.", "Documento RTF"),
        new(ExportFormatId.Html, "html", "HTML", "Documentos", "Página web autónoma con tema claro u oscuro estilo GitHub.", "Página HTML"),
        new(ExportFormatId.Pptx, "pptx", "PPTX", "Presentaciones", "Presentación PowerPoint dividida por títulos o separadores.", "Presentación PowerPoint"),
        new(ExportFormatId.Ppsx, "ppsx", "PPSX", "Presentaciones", "Presentación PowerPoint de reproducción directa.", "Presentación PPSX"),
        new(ExportFormatId.Odp, "odp", "ODP", "Presentaciones", "Presentación OpenDocument (LibreOffice Impress).", "Presentación OpenDocument"),
        new(ExportFormatId.Xlsx, "xlsx", "XLSX", "Tablas", "Libro de Excel con una hoja por tabla (o secciones).", "Libro de Excel"),
        new(ExportFormatId.Ods, "ods", "ODS", "Tablas", "Hoja de cálculo OpenDocument (LibreOffice Calc).", "Hoja OpenDocument"),
        new(ExportFormatId.Csv, "csv", "CSV", "Tablas", "Valores separados por coma o punto y coma (UTF-8 con BOM).", "Archivo CSV"),
        new(ExportFormatId.Json, "json", "JSON", "Datos", "Estructura JSON legible con bloques y tablas como objetos.", "Archivo JSON"),
        new(ExportFormatId.Xml, "xml", "XML", "Datos", "Documento XML estructurado con secciones, listas y tablas.", "Archivo XML"),
    ];

    public static ExportFormatInfo GetFormatInfo(ExportFormatId id) =>
        Formats.First(f => f.Id == id);

    public static Task ExportAsync(
        string markdown,
        string outputPath,
        ExportFormatId format,
        ExportOptions? options = null,
        CancellationToken ct = default,
        IProgress<int>? progress = null)
    {
        options ??= new ExportOptions();
        return Task.Run(() => ExportCore(markdown, outputPath, format, options, ct, progress), ct);
    }

    static void ExportCore(
        string markdown,
        string outputPath,
        ExportFormatId format,
        ExportOptions options,
        CancellationToken ct,
        IProgress<int>? progress)
    {
        ct.ThrowIfCancellationRequested();
        progress?.Report(15);

        var fullOutput = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        if (format == ExportFormatId.Html)
        {
            progress?.Report(50);
            HtmlExporter.Export(markdown, fullOutput, options);
            progress?.Report(100);
            return;
        }

        progress?.Report(35);
        var blocks = MarkdownDocModel.Parse(markdown);
        ct.ThrowIfCancellationRequested();
        progress?.Report(65);

        switch (format)
        {
            case ExportFormatId.Pdf:
                PdfExporter.Export(blocks, fullOutput, options);
                break;
            case ExportFormatId.Docx:
                DocxExporter.Export(blocks, fullOutput);
                break;
            case ExportFormatId.Odt:
                OpenDocumentExporter.ExportOdt(blocks, fullOutput);
                break;
            case ExportFormatId.Rtf:
                RtfExporter.Export(blocks, fullOutput);
                break;
            case ExportFormatId.Pptx:
                PptxExporter.Export(blocks, fullOutput, isSlideshow: false, options);
                break;
            case ExportFormatId.Ppsx:
                PptxExporter.Export(blocks, fullOutput, isSlideshow: true, options);
                break;
            case ExportFormatId.Odp:
                OpenDocumentExporter.ExportOdp(blocks, fullOutput, options);
                break;
            case ExportFormatId.Xlsx:
                SpreadsheetExporter.ExportXlsx(blocks, fullOutput);
                break;
            case ExportFormatId.Ods:
                OpenDocumentExporter.ExportOds(blocks, fullOutput);
                break;
            case ExportFormatId.Csv:
                SpreadsheetExporter.ExportCsv(blocks, fullOutput, options);
                break;
            case ExportFormatId.Json:
                StructuredDataExporter.ExportJson(blocks, fullOutput, options);
                break;
            case ExportFormatId.Xml:
                StructuredDataExporter.ExportXml(blocks, fullOutput, options);
                break;
            default:
                throw new NotSupportedException($"Formato de exportación no soportado: {format}");
        }

        progress?.Report(100);
    }
}
