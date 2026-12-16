using System.Collections.Generic;

namespace MdViewer.Conversion;

/// <summary>
/// Resultado de convertir un documento a Markdown.
/// </summary>
public sealed record ConversionResult(
    string SourcePath,
    string Markdown,
    IReadOnlyList<string> Warnings);
