using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MdViewer.Conversion;

/// <summary>
/// Fachada única para convertir documentos (PDF, Office, OpenDocument, RTF, CSV, HTML, JSON y XML) a Markdown optimizado para IA.
/// </summary>
public static class DocumentConverterService
{
    static DocumentConverterService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static readonly IReadOnlyList<string> SupportedExtensions =
    [
        ".pdf",
        ".doc", ".docx", ".rtf", ".odt",
        ".ppt", ".pptx", ".pps", ".ppsx", ".odp",
        ".xls", ".xlsx", ".xlsm", ".csv", ".ods",
        ".html", ".htm", ".json", ".xml",
    ];

    static readonly HashSet<string> ExtensionSet = new(SupportedExtensions, StringComparer.OrdinalIgnoreCase);

    static readonly HashSet<string> ExcludedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", "node_modules", ".vs", ".idea", ".vscode", "bin", "obj",
        ".cache", ".local", "dist", "build", "$RECYCLE.BIN", "System Volume Information",
        ".Trash", ".Trashes"
    };

    public static bool IsSupported(string? path) =>
        !string.IsNullOrWhiteSpace(path) && ExtensionSet.Contains(Path.GetExtension(path));

    /// <summary>
    /// Enumera recursivamente los archivos soportados dentro de una carpeta, ignorando directorios técnicos y ocultos.
    /// </summary>
    public static IEnumerable<string> EnumerateSupportedFiles(string folderPath)
    {
        if (!Directory.Exists(folderPath)) yield break;

        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(folderPath));

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current).OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                if (IsSupported(file) && !Path.GetFileName(file).StartsWith("~$", StringComparison.Ordinal))
                {
                    yield return file;
                }
            }

            IEnumerable<string> dirs;
            try
            {
                dirs = Directory.EnumerateDirectories(current).OrderByDescending(d => d, StringComparer.CurrentCultureIgnoreCase);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var dir in dirs)
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith('.') || ExcludedDirs.Contains(name)) continue;
                pending.Push(dir);
            }
        }
    }

    /// <summary>
    /// Convierte un archivo soportado a Markdown de forma asíncrona.
    /// </summary>
    public static Task<ConversionResult> ConvertAsync(
        string filePath,
        ConversionOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= new ConversionOptions();
        return Task.Run(() => ConvertCore(filePath, options, ct), ct);
    }

    static ConversionResult ConvertCore(string filePath, ConversionOptions options, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"No se encontró el archivo: {fullPath}", fullPath);
        }

        var ext = Path.GetExtension(fullPath).ToLowerInvariant();
        if (!ExtensionSet.Contains(ext))
        {
            throw new NotSupportedException($"Formato no soportado: {ext}");
        }

        var warnings = new List<string>();

        var rawMarkdown = ext switch
        {
            ".pdf" => PdfConverter.Convert(fullPath, options, warnings),
            ".docx" => DocxConverter.Convert(fullPath, options, warnings),
            ".doc" => DocConverter.Convert(fullPath, options, warnings),
            ".rtf" => RtfConverter.Convert(fullPath, options, warnings),
            ".odt" => OpenDocumentConverter.ConvertOdt(fullPath, options, warnings),
            ".pptx" or ".ppsx" => PptxConverter.Convert(fullPath, options, warnings),
            ".ppt" or ".pps" => PptConverter.Convert(fullPath, options, warnings),
            ".odp" => OpenDocumentConverter.ConvertOdp(fullPath, options, warnings),
            ".xls" or ".xlsx" or ".xlsm" => SpreadsheetConverter.Convert(fullPath, options, warnings),
            ".csv" => SpreadsheetConverter.ConvertCsv(fullPath, options, warnings),
            ".ods" => OpenDocumentConverter.ConvertOds(fullPath, options, warnings),
            ".html" or ".htm" => HtmlConverter.Convert(fullPath, options, warnings),
            ".json" => StructuredDataConverter.ConvertJson(fullPath, options, warnings),
            ".xml" => StructuredDataConverter.ConvertXml(fullPath, options, warnings),
            _ => throw new NotSupportedException($"Formato no soportado: {ext}"),
        };

        ct.ThrowIfCancellationRequested();

        var clean = MarkdownCleaner.Clean(rawMarkdown, options);
        return new ConversionResult(fullPath, clean, warnings);
    }
}
