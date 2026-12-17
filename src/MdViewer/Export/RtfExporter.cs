using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MdViewer.Export;

/// <summary>
/// Exporta el modelo Markdown a RTF compatible con Word, WordPad y LibreOffice Writer (con escapes Unicode \uN?).
/// </summary>
internal static class RtfExporter
{
    public static void Export(IReadOnlyList<MdBlock> blocks, string outputPath)
    {
        var sb = new StringBuilder();
        sb.Append(@"{\rtf1\ansi\deff0\uc1");
        sb.Append(@"{\fonttbl{\f0 Segoe UI;}{\f1 Consolas;}}");
        sb.Append(@"{\colortbl;\red31\green35\blue40;\red89\green99\blue110;\red9\green105\blue218;}");
        sb.Append(@"\cf1\fs22 ");

        AppendBlocks(blocks, sb, indentTwips: 0);

        sb.Append('}');
        File.WriteAllText(outputPath, sb.ToString(), Encoding.ASCII);
    }

    static void AppendBlocks(IReadOnlyList<MdBlock> blocks, StringBuilder sb, int indentTwips)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MdHeading h:
                    var fs = h.Level switch { 1 => 40, 2 => 32, 3 => 26, 4 => 24, _ => 22 };
                    sb.Append($@"\pard\sb180\sa100\li{indentTwips}\b\fs{fs} ");
                    AppendInlines(h.Inlines, sb);
                    sb.Append(@"\b0\fs22\par ");
                    break;

                case MdParagraph p:
                    sb.Append($@"\pard\sa140\li{indentTwips} ");
                    AppendInlines(p.Inlines, sb);
                    sb.Append(@"\par ");
                    break;

                case MdList list:
                    AppendList(list, sb, indentTwips, level: 0);
                    break;

                case MdQuote q:
                    foreach (var qb in q.Blocks)
                    {
                        if (qb is MdParagraph qp)
                        {
                            sb.Append($@"\pard\sa120\li{indentTwips + 360}\cf2 ");
                            AppendInlines(qp.Inlines, sb);
                            sb.Append(@"\cf1\par ");
                        }
                        else
                        {
                            AppendBlocks([qb], sb, indentTwips + 360);
                        }
                    }
                    break;

                case MdCodeBlock code:
                    sb.Append($@"\pard\sa140\li{indentTwips + 180}\f1\fs19 ");
                    var firstLine = true;
                    foreach (var line in code.Code.AsSpan().EnumerateLines())
                    {
                        if (!firstLine) sb.Append(@"\line ");
                        firstLine = false;
                        AppendEscapedText(line.ToString(), sb);
                    }
                    sb.Append(@"\f0\fs22\par ");
                    break;

                case MdTable table:
                    AppendTable(table, sb, indentTwips);
                    break;

                case MdThematicBreak:
                    sb.Append($@"\pard\sa140\li{indentTwips} ");
                    AppendEscapedText("---", sb);
                    sb.Append(@"\par ");
                    break;
            }
        }
    }

    static void AppendList(MdList list, StringBuilder sb, int baseIndent, int level)
    {
        var num = list.Start;
        var indent = baseIndent + (level + 1) * 360;

        foreach (var item in list.Items)
        {
            if (item.PrimaryInlines.Count > 0)
            {
                var marker = list.IsOrdered ? $"{num}. " : "• ";
                num++;
                sb.Append($@"\pard\sa80\li{indent}\fi-240 ");
                AppendEscapedText(marker, sb);
                AppendInlines(item.PrimaryInlines, sb);
                sb.Append(@"\par ");
            }

            foreach (var sub in item.Blocks)
            {
                if (sub is MdList nested)
                {
                    AppendList(nested, sb, baseIndent, level + 1);
                }
                else if (sub is not MdParagraph)
                {
                    AppendBlocks([sub], sb, indent);
                }
            }
        }
    }

    static void AppendInlines(IReadOnlyList<MdInline> inlines, StringBuilder sb)
    {
        foreach (var inline in inlines)
        {
            if (inline.Bold) sb.Append(@"\b ");
            if (inline.Italic) sb.Append(@"\i ");
            if (inline.Strike) sb.Append(@"\strike ");
            if (inline.Code) sb.Append(@"\f1 ");
            if (!string.IsNullOrWhiteSpace(inline.LinkUrl)) sb.Append(@"\cf3\ul ");

            AppendEscapedText(inline.Text, sb);

            if (!string.IsNullOrWhiteSpace(inline.LinkUrl)) sb.Append(@"\ul0\cf1 ");
            if (inline.Code) sb.Append(@"\f0 ");
            if (inline.Strike) sb.Append(@"\strike0 ");
            if (inline.Italic) sb.Append(@"\i0 ");
            if (inline.Bold) sb.Append(@"\b0 ");
        }
    }

    static void AppendTable(MdTable table, StringBuilder sb, int indentTwips)
    {
        if (table.Rows.Count == 0) return;
        var colCount = table.Rows.Max(r => r.Count);
        if (colCount == 0) return;

        var totalTwips = 9000 - indentTwips;
        var colWidth = Math.Max(800, totalTwips / colCount);

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var isHeader = table.HasHeader && r == 0;
            sb.Append($@"\trowd\trgaph108\trleft{indentTwips}");
            for (var c = 0; c < colCount; c++)
            {
                var rightEdge = indentTwips + (c + 1) * colWidth;
                sb.Append(@"\clbrdrt\brdrs\brdrw10\clbrdrl\brdrs\brdrw10\clbrdrb\brdrs\brdrw10\clbrdrr\brdrs\brdrw10");
                sb.Append($@"\cellx{rightEdge}");
            }

            for (var c = 0; c < colCount; c++)
            {
                sb.Append(@"\pard\intbl ");
                if (isHeader) sb.Append(@"\b ");
                if (c < table.Rows[r].Count)
                {
                    AppendInlines(table.Rows[r][c], sb);
                }
                if (isHeader) sb.Append(@"\b0 ");
                sb.Append(@"\cell ");
            }
            sb.Append(@"\row ");
        }
    }

    static void AppendEscapedText(string text, StringBuilder sb)
    {
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '\\': sb.Append(@"\\"); break;
                case '{': sb.Append(@"\{"); break;
                case '}': sb.Append(@"\}"); break;
                case '\n': sb.Append(@"\line "); break;
                case '\r': break;
                case '\t': sb.Append(@"\tab "); break;
                default:
                    if (ch < 128)
                    {
                        sb.Append(ch);
                    }
                    else
                    {
                        var signed = unchecked((short)ch);
                        sb.Append(@"\u").Append(signed).Append('?');
                    }
                    break;
            }
        }
    }
}
