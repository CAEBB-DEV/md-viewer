using System;
using System.Globalization;
using System.Text;

namespace MdViewer.Conversion;

/// <summary>
/// Estimador rápido y sin dependencias del número aproximado de tokens BPE y formato de tamaños.
/// </summary>
public static class TokenEstimator
{
    static readonly CultureInfo EsCulture = CultureInfo.GetCultureInfo("es");

    /// <summary>
    /// Estima la cantidad de tokens para tokenizadores BPE modernos (GPT / Claude / Gemini).
    /// </summary>
    public static int Estimate(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;

        var tokens = 0;
        var i = 0;
        var len = text.Length;

        while (i < len)
        {
            var c = text[i];

            if (char.IsWhiteSpace(c))
            {
                // Saltos de línea consecutivos cuentan como un token estructural breve
                if (c == '\n')
                {
                    tokens++;
                }
                i++;
                continue;
            }

            if (IsCjk(c))
            {
                tokens++;
                i++;
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                var start = i;
                var isNumeric = char.IsDigit(c);
                i++;
                while (i < len && (char.IsLetterOrDigit(text[i]) || (isNumeric && (text[i] == '.' || text[i] == ','))))
                {
                    if (!char.IsDigit(text[i])) isNumeric = false;
                    i++;
                }

                var runLen = i - start;
                tokens += runLen <= 4 ? 1 : (int)Math.Ceiling(runLen / 4.0);
                continue;
            }

            // Agrupa puntuación repetida (por ejemplo "---", "```", "**") como pocos tokens
            var punctChar = c;
            var punctStart = i;
            i++;
            while (i < len && text[i] == punctChar && i - punctStart < 4)
            {
                i++;
            }
            tokens++;
        }

        return tokens;
    }

    /// <summary>Formatea un conteo de tokens estimado (p. ej. "~450 tokens" o "~1 240 tokens").</summary>
    public static string FormatTokens(int tokens) =>
        $"~{tokens.ToString("N0", EsCulture)} {(tokens == 1 ? "token" : "tokens")}";

    /// <summary>Formatea un tamaño en bytes de forma legible (B, KB, MB).</summary>
    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{(bytes / 1024.0).ToString("0.#", EsCulture)} KB";
        return $"{(bytes / (1024.0 * 1024.0)).ToString("0.##", EsCulture)} MB";
    }

    /// <summary>Cuenta el número de bytes UTF-8 del texto.</summary>
    public static int Utf8ByteCount(string? text) =>
        string.IsNullOrEmpty(text) ? 0 : Encoding.UTF8.GetByteCount(text);

    static bool IsCjk(char c) =>
        (c >= '\u4E00' && c <= '\u9FFF') ||
        (c >= '\u3040' && c <= '\u30FF') ||
        (c >= '\uAC00' && c <= '\uD7AF');
}
