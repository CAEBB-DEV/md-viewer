using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace MdViewer.Conversion;

/// <summary>
/// Limpieza y compactación de Markdown para maximizar densidad semántica y evitar etiquetas HTML innecesarias.
/// </summary>
public static partial class MarkdownCleaner
{
    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex MultiInlineSpaces();

    [GeneratedRegex(@"[ \t\r\n]+")]
    private static partial Regex AnyWhitespace();

    /// <summary>
    /// Normaliza saltos de línea, limpia caracteres invisibles/de control, compacta espacios y elimina líneas en blanco redundantes.
    /// </summary>
    public static string Clean(string? markdown, ConversionOptions options)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;

        var normalized = StripInvisibleAndNormalizeSpaces(markdown);
        var result = new List<string>();
        var inFence = false;
        var blankRun = 0;

        foreach (var rawLine in normalized.AsSpan().EnumerateLines())
        {
            var lineSpan = rawLine.TrimEnd();
            var trimmedStart = lineSpan.TrimStart();

            if (trimmedStart.StartsWith("```", StringComparison.Ordinal) ||
                trimmedStart.StartsWith("~~~", StringComparison.Ordinal))
            {
                inFence = !inFence;
                blankRun = 0;
                result.Add(lineSpan.ToString());
                continue;
            }

            if (inFence)
            {
                result.Add(lineSpan.ToString());
                continue;
            }

            if (lineSpan.Length == 0)
            {
                blankRun++;
                if (blankRun <= (options.CompactWhitespace ? 1 : 2) && result.Count > 0)
                {
                    result.Add(string.Empty);
                }
                continue;
            }

            blankRun = 0;
            var line = lineSpan.ToString();

            if (options.CompactWhitespace && !trimmedStart.StartsWith('|'))
            {
                // Preserva la sangría inicial (listas anidadas) y compacta espacios múltiples internos
                var indentLen = lineSpan.Length - trimmedStart.Length;
                var indent = indentLen > 0 ? line[..indentLen] : string.Empty;
                var collapsed = MultiInlineSpaces().Replace(line[indentLen..], " ");
                line = indent + collapsed;
            }

            result.Add(line);
        }

        while (result.Count > 0 && result[^1].Length == 0)
        {
            result.RemoveAt(result.Count - 1);
        }

        return string.Join('\n', result);
    }

    /// <summary>
    /// Formatea una matriz de celdas como tabla GFM compacta sin HTML (&lt;br&gt;) ni relleno excesivo de espacios.
    /// Elimina filas completamente vacías y columnas vacías en todas las filas.
    /// </summary>
    public static string FormatTable(IReadOnlyList<IReadOnlyList<string>> rawRows, bool compact)
    {
        if (rawRows.Count == 0) return string.Empty;

        var sanitizedRows = new List<List<string>>(rawRows.Count);
        var maxCols = 0;

        foreach (var rawRow in rawRows)
        {
            var row = new List<string>(rawRow.Count);
            var hasContent = false;
            foreach (var rawCell in rawRow)
            {
                var cell = NormalizeCell(rawCell);
                if (cell.Length > 0) hasContent = true;
                row.Add(cell);
            }

            if (hasContent)
            {
                if (row.Count > maxCols) maxCols = row.Count;
                sanitizedRows.Add(row);
            }
        }

        if (sanitizedRows.Count == 0 || maxCols == 0) return string.Empty;

        // Identifica columnas con al menos un dato no vacío
        var activeCols = new List<int>(maxCols);
        for (var col = 0; col < maxCols; col++)
        {
            var anyNonEmpty = false;
            for (var r = 0; r < sanitizedRows.Count; r++)
            {
                if (col < sanitizedRows[r].Count && sanitizedRows[r][col].Length > 0)
                {
                    anyNonEmpty = true;
                    break;
                }
            }
            if (anyNonEmpty) activeCols.Add(col);
        }

        if (activeCols.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        AppendTableRow(sb, sanitizedRows[0], activeCols, compact);

        sb.Append('|');
        for (var i = 0; i < activeCols.Count; i++)
        {
            sb.Append(compact ? "---|" : " --- |");
        }
        sb.Append('\n');

        for (var r = 1; r < sanitizedRows.Count; r++)
        {
            AppendTableRow(sb, sanitizedRows[r], activeCols, compact);
        }

        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// Limpia caracteres invisibles (ZWSP, BOM, soft hyphen) y normaliza espacios Unicode a ASCII.
    /// </summary>
    public static string StripInvisibleAndNormalizeSpaces(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;

        // Ruta rápida sin asignaciones si todo el texto ya está limpio
        var firstDirty = -1;
        for (var i = 0; i < text.Length; i++)
        {
            if (NeedsNormalization(text[i]))
            {
                firstDirty = i;
                break;
            }
        }
        if (firstDirty < 0) return text;

        var sb = new StringBuilder(text.Length);
        sb.Append(text, 0, firstDirty);
        for (var i = firstDirty; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '\u200B' or '\u200C' or '\u200D' or '\uFEFF' or '\u00AD')
                continue;

            if (c is '\u00A0' or >= '\u2000' and <= '\u200A' or '\u202F' or '\u205F' or '\u3000')
            {
                sb.Append(' ');
                continue;
            }

            if (char.IsControl(c) && c is not '\n' and not '\r' and not '\t')
                continue;

            sb.Append(c);
        }
        return sb.ToString();
    }

    static bool NeedsNormalization(char c) =>
        c is '\u200B' or '\u200C' or '\u200D' or '\uFEFF' or '\u00AD'
            or '\u00A0' or >= '\u2000' and <= '\u200A' or '\u202F' or '\u205F' or '\u3000'
        || (char.IsControl(c) && c is not '\n' and not '\r' and not '\t');

    static string NormalizeCell(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var clean = StripInvisibleAndNormalizeSpaces(value);
        clean = AnyWhitespace().Replace(clean, " ").Trim();
        return clean.Replace("|", "\\|", StringComparison.Ordinal);
    }

    static void AppendTableRow(StringBuilder sb, List<string> row, List<int> activeCols, bool compact)
    {
        sb.Append('|');
        foreach (var col in activeCols)
        {
            var val = col < row.Count ? row[col] : string.Empty;
            if (compact)
            {
                sb.Append(val).Append('|');
            }
            else
            {
                sb.Append(' ').Append(val).Append(" |");
            }
        }
        sb.Append('\n');
    }
}
