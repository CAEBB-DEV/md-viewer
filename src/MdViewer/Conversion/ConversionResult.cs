using System.Collections.Generic;

namespace MdViewer.Conversion;

/// <summary>
/// Resultado de convertir un documento a Markdown, incluyendo métricas de tamaño y tokens estimados.
/// </summary>
public sealed record ConversionResult(
    string SourcePath,
    string Markdown,
    long SourceBytes,
    int MarkdownBytes,
    int EstimatedTokens,
    IReadOnlyList<string> Warnings);
