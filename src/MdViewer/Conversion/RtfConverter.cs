using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace MdViewer.Conversion;

/// <summary>
/// Convierte documentos RTF (.rtf o archivos .doc en formato RTF) a Markdown limpio.
/// </summary>
public static class RtfConverter
{
    static readonly HashSet<string> SkippedDestinations = new(StringComparer.Ordinal)
    {
        "fonttbl", "colortbl", "stylesheet", "info", "pict", "object",
        "header", "headerl", "headerr", "headerf",
        "footer", "footerl", "footerr", "footerf",
        "listtable", "listoverridetable", "rsidtbl", "generator",
        "themedata", "colorschememapping", "latentstyles", "datastore",
        "xmlnstbl", "ftnsep", "ftnsepc", "aftnsep", "aftnsepc",
    };

    static readonly char[] Cp1252Chars = BuildCp1252Table();

    static char[] BuildCp1252Table()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var cp1252 = Encoding.GetEncoding(1252);
        var bytes = new byte[256];
        for (var k = 0; k < 256; k++) bytes[k] = (byte)k;
        return cp1252.GetChars(bytes);
    }

    public static string Convert(string filePath, ConversionOptions options, List<string> warnings)
    {
        var rtf = File.ReadAllText(filePath, Encoding.Latin1);
        if (!rtf.AsSpan().TrimStart().StartsWith(@"{\rtf", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("El archivo .rtf no tiene una cabecera RTF válida.");
        }

        var output = new StringBuilder();
        var cellBuffer = new StringBuilder();
        var currentRow = new List<string>();
        var pendingTable = new List<IReadOnlyList<string>>();

        var groupStack = new Stack<(bool Skip, int Uc)>();
        var skipCurrent = false;
        var ucSkipCount = 1;
        var inTableRow = false;
        var i = 0;

        void FlushTable()
        {
            if (pendingTable.Count == 0) return;
            var tableMd = MarkdownCleaner.FormatTable(pendingTable, options.CompactTables);
            pendingTable.Clear();
            if (tableMd.Length > 0)
            {
                if (output.Length > 0) output.Append("\n\n");
                output.Append(tableMd).Append("\n\n");
            }
        }

        void AppendText(string text)
        {
            if (skipCurrent) return;
            if (inTableRow) cellBuffer.Append(text);
            else
            {
                FlushTable();
                output.Append(text);
            }
        }

        void AppendChar(char ch)
        {
            if (skipCurrent) return;
            if (inTableRow) cellBuffer.Append(ch);
            else
            {
                FlushTable();
                output.Append(ch);
            }
        }

        while (i < rtf.Length)
        {
            var c = rtf[i];
            if (c == '{')
            {
                groupStack.Push((skipCurrent, ucSkipCount));
                i++;
                continue;
            }
            if (c == '}')
            {
                if (groupStack.Count > 0)
                {
                    (skipCurrent, ucSkipCount) = groupStack.Pop();
                }
                else
                {
                    skipCurrent = false;
                }
                i++;
                continue;
            }

            if (c == '\\')
            {
                i++;
                if (i >= rtf.Length) break;

                var next = rtf[i];
                if (next is '\\' or '{' or '}')
                {
                    AppendChar(next);
                    i++;
                    continue;
                }
                if (next == '\'')
                {
                    if (i + 2 < rtf.Length &&
                        byte.TryParse(rtf.AsSpan(i + 1, 2), NumberStyles.HexNumber, null, out var b))
                    {
                        AppendChar(Cp1252Chars[b]);
                        i += 3;
                    }
                    else i++;
                    continue;
                }
                if (next == '~')
                {
                    AppendChar(' ');
                    i++;
                    continue;
                }
                if (next == '*')
                {
                    skipCurrent = true;
                    i++;
                    continue;
                }
                if (next is '\r' or '\n')
                {
                    i++;
                    continue;
                }

                var wordStart = i;
                while (i < rtf.Length && char.IsLetter(rtf[i])) i++;
                var word = rtf[wordStart..i];

                var numStart = i;
                if (i < rtf.Length && (rtf[i] == '-' || char.IsDigit(rtf[i])))
                {
                    i++;
                    while (i < rtf.Length && char.IsDigit(rtf[i])) i++;
                }
                var numStr = rtf[numStart..i];
                if (i < rtf.Length && rtf[i] == ' ') i++;

                if (word.Length == 0) continue;

                if (SkippedDestinations.Contains(word))
                {
                    skipCurrent = true;
                    continue;
                }

                if (word == "uc" && int.TryParse(numStr, out var uc))
                {
                    ucSkipCount = Math.Clamp(uc, 0, 8);
                    continue;
                }

                if (skipCurrent) continue;

                switch (word)
                {
                    case "trowd":
                    case "intbl":
                        inTableRow = true;
                        break;
                    case "cell":
                        currentRow.Add(cellBuffer.ToString().Trim());
                        cellBuffer.Clear();
                        inTableRow = true;
                        break;
                    case "row":
                        if (cellBuffer.Length > 0)
                        {
                            currentRow.Add(cellBuffer.ToString().Trim());
                            cellBuffer.Clear();
                        }
                        if (currentRow.Count > 0)
                        {
                            pendingTable.Add(currentRow.ToArray());
                            currentRow.Clear();
                        }
                        inTableRow = false;
                        break;
                    case "par":
                    case "line":
                        if (inTableRow)
                        {
                            cellBuffer.Append(' ');
                        }
                        else
                        {
                            FlushTable();
                            output.Append("\n\n");
                        }
                        break;
                    case "tab":
                        AppendChar(' ');
                        break;
                    case "emdash":
                        AppendChar('—');
                        break;
                    case "endash":
                        AppendChar('–');
                        break;
                    case "bullet":
                        AppendText("- ");
                        break;
                    case "u" when int.TryParse(numStr, out var codePoint):
                        if (codePoint < 0) codePoint += 65536;
                        AppendChar((char)codePoint);
                        // Omite los caracteres de respaldo RTF (\ucN) que siguen a \uN
                        var skipped = 0;
                        while (skipped < ucSkipCount && i < rtf.Length && rtf[i] is not '\\' and not '{' and not '}')
                        {
                            if (rtf[i] is not '\r' and not '\n') skipped++;
                            i++;
                        }
                        break;
                }
                continue;
            }

            if (c is not '\r' and not '\n')
            {
                AppendChar(c);
            }
            i++;
        }

        FlushTable();

        var result = output.ToString();
        if (string.IsNullOrWhiteSpace(result))
        {
            warnings.Add("El documento RTF no contiene texto extraíble.");
            return string.Empty;
        }
        return result;
    }
}
