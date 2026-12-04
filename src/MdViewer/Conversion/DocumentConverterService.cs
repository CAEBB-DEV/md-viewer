using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MdViewer.Conversion;

/// <summary>
/// Fachada única para convertir documentos PDF y Office (.doc, .docx, .ppt, .pptx, .xls, .xlsx) a Markdown optimizado para IA.
/// </summary>
public static class DocumentConverterService
{
    static DocumentConverterService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static readonly IReadOnlyList<string> SupportedExtensions =
        [".pdf", ".doc", ".docx", ".ppt", ".pptx", ".xls", ".xlsx"];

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

        var sourceBytes = new FileInfo(fullPath).Length;
        var warnings = new List<string>();

        var rawMarkdown = ext switch
        {
            ".pdf" => PdfConverter.Convert(fullPath, options, warnings),
            ".docx" => DocxConverter.Convert(fullPath, options, warnings),
            ".doc" => DocConverter.Convert(fullPath, options, warnings),
            ".pptx" => PptxConverter.Convert(fullPath, options, warnings),
            ".ppt" => PptConverter.Convert(fullPath, options, warnings),
            ".xls" or ".xlsx" => SpreadsheetConverter.Convert(fullPath, options, warnings),
            _ => throw new NotSupportedException($"Formato no soportado: {ext}"),
        };

        ct.ThrowIfCancellationRequested();

        var clean = MarkdownCleaner.Clean(rawMarkdown, options);

        if (options.IncludeSourceHeader && clean.Length > 0 && !clean.StartsWith("# ", StringComparison.Ordinal))
        {
            clean = $"# {Path.GetFileNameWithoutExtension(fullPath)}\n\n{clean}";
        }

        var mdBytes = TokenEstimator.Utf8ByteCount(clean);
        var tokens = TokenEstimator.Estimate(clean);

        return new ConversionResult(fullPath, clean, sourceBytes, mdBytes, tokens, warnings);
    }

    /// <summary>
    /// Calcula la ruta de salida .md junto al original o en la carpeta elegida, evitando colisiones si overwrite es false.
    /// </summary>
    public static string ResolveOutputPath(string sourcePath, string? outputFolder, bool overwrite)
    {
        var dir = string.IsNullOrWhiteSpace(outputFolder)
            ? Path.GetDirectoryName(Path.GetFullPath(sourcePath))!
            : Path.GetFullPath(outputFolder);
        var baseName = Path.GetFileNameWithoutExtension(sourcePath);
        var candidate = Path.Combine(dir, baseName + ".md");

        if (overwrite || !File.Exists(candidate))
        {
            return candidate;
        }

        var n = 2;
        while (true)
        {
            var numbered = Path.Combine(dir, $"{baseName} ({n}).md");
            if (!File.Exists(numbered)) return numbered;
            n++;
        }
    }
}
