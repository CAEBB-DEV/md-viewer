using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace MdViewer.Conversion;

/// <summary>
/// Convierte documentos HTML (.html, .htm) a Markdown compacto omitiendo scripts, estilos e imágenes redundantes.
/// </summary>
public static partial class HtmlConverter
{
    static readonly HashSet<string> IgnoredTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "noscript", "svg", "canvas", "iframe", "template", "head",
    };

    static readonly HashSet<string> BlockTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "section", "article", "main", "header", "footer", "aside", "nav", "figure", "figcaption", "details", "summary",
    };

    [GeneratedRegex(@"\s+")]
    private static partial Regex CollapseWs();

    public static string Convert(string filePath, ConversionOptions options, List<string> warnings)
    {
        var doc = new HtmlDocument();
        doc.Load(filePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

        var root = doc.DocumentNode.SelectSingleNode("//body") ?? doc.DocumentNode;
        var sb = new StringBuilder();
        var previousWasList = false;

        AppendBlocks(root, sb, options, ref previousWasList);

        // Si no hay H1 en el cuerpo y el <title> aporta contexto útil, úsalo como encabezado
        var title = doc.DocumentNode.SelectSingleNode("//head/title")?.InnerText;
        if (!string.IsNullOrWhiteSpace(title))
        {
            var decodedTitle = CollapseWs().Replace(HtmlEntity.DeEntitize(title), " ").Trim();
            var content = sb.ToString();
            if (decodedTitle.Length > 0 && !content.StartsWith("# ", StringComparison.Ordinal))
            {
                sb.Clear();
                sb.Append("# ").Append(decodedTitle);
                if (content.Length > 0) sb.Append("\n\n").Append(content);
            }
        }

        var result = sb.ToString();
        if (string.IsNullOrWhiteSpace(result))
        {
            warnings.Add("El archivo HTML no contiene texto extraíble.");
            return string.Empty;
        }
        return result;
    }

    static void AppendBlocks(HtmlNode container, StringBuilder sb, ConversionOptions options, ref bool previousWasList)
    {
        var inlineBuf = new StringBuilder();

        foreach (var node in container.ChildNodes)
        {
            if (node.NodeType == HtmlNodeType.Comment) continue;

            if (node.NodeType == HtmlNodeType.Text)
            {
                AppendInlineNode(node, inlineBuf, options);
                continue;
            }

            if (node.NodeType != HtmlNodeType.Element) continue;
            var tag = node.Name;
            if (IgnoredTags.Contains(tag)) continue;

            if (tag.Length == 2 && (tag[0] == 'h' || tag[0] == 'H') && tag[1] is >= '1' and <= '6')
            {
                FlushInline(inlineBuf, sb, ref previousWasList);
                var text = ExtractInline(node, options).Trim();
                if (text.Length > 0)
                {
                    AppendBlock(sb, $"{new string('#', tag[1] - '0')} {text}", isList: false, ref previousWasList);
                }
                continue;
            }

            if (tag.Equals("ul", StringComparison.OrdinalIgnoreCase) || tag.Equals("ol", StringComparison.OrdinalIgnoreCase))
            {
                FlushInline(inlineBuf, sb, ref previousWasList);
                var listMd = ExtractList(node, ordered: tag.Equals("ol", StringComparison.OrdinalIgnoreCase), depth: 0, options);
                if (listMd.Length > 0)
                {
                    AppendBlock(sb, listMd, isList: true, ref previousWasList);
                }
                continue;
            }

            if (tag.Equals("table", StringComparison.OrdinalIgnoreCase))
            {
                FlushInline(inlineBuf, sb, ref previousWasList);
                var tableMd = ExtractTable(node, options);
                if (tableMd.Length > 0)
                {
                    AppendBlock(sb, tableMd, isList: false, ref previousWasList);
                }
                continue;
            }

            if (tag.Equals("pre", StringComparison.OrdinalIgnoreCase))
            {
                FlushInline(inlineBuf, sb, ref previousWasList);
                var codeNode = node.SelectSingleNode(".//code") ?? node;
                var codeText = HtmlEntity.DeEntitize(codeNode.InnerText).Replace("\r\n", "\n", StringComparison.Ordinal).Trim('\r', '\n');
                if (codeText.Length > 0)
                {
                    var lang = ExtractCodeLanguage(codeNode);
                    AppendBlock(sb, $"```{lang}\n{codeText}\n```", isList: false, ref previousWasList);
                }
                continue;
            }

            if (tag.Equals("blockquote", StringComparison.OrdinalIgnoreCase))
            {
                FlushInline(inlineBuf, sb, ref previousWasList);
                var innerSb = new StringBuilder();
                var innerList = false;
                AppendBlocks(node, innerSb, options, ref innerList);
                var quoteText = innerSb.ToString().Trim();
                if (quoteText.Length > 0)
                {
                    var quoted = string.Join('\n', quoteText.Split('\n').Select(l => l.Length == 0 ? ">" : "> " + l));
                    AppendBlock(sb, quoted, isList: false, ref previousWasList);
                }
                continue;
            }

            if (tag.Equals("hr", StringComparison.OrdinalIgnoreCase))
            {
                FlushInline(inlineBuf, sb, ref previousWasList);
                AppendBlock(sb, "---", isList: false, ref previousWasList);
                continue;
            }

            if (BlockTags.Contains(tag))
            {
                FlushInline(inlineBuf, sb, ref previousWasList);
                AppendBlocks(node, sb, options, ref previousWasList);
                continue;
            }

            AppendInlineNode(node, inlineBuf, options);
        }

        FlushInline(inlineBuf, sb, ref previousWasList);
    }

    static void FlushInline(StringBuilder inlineBuf, StringBuilder sb, ref bool previousWasList)
    {
        var text = inlineBuf.ToString().Trim();
        inlineBuf.Clear();
        if (text.Length > 0)
        {
            AppendBlock(sb, text, isList: false, ref previousWasList);
        }
    }

    static void AppendBlock(StringBuilder sb, string block, bool isList, ref bool previousWasList)
    {
        if (sb.Length > 0)
        {
            sb.Append(isList && previousWasList ? "\n" : "\n\n");
        }
        sb.Append(block);
        previousWasList = isList;
    }

    static string ExtractInline(HtmlNode container, ConversionOptions options)
    {
        var sb = new StringBuilder();
        foreach (var child in container.ChildNodes)
        {
            AppendInlineNode(child, sb, options);
        }
        return sb.ToString();
    }

    static void AppendInlineNode(HtmlNode node, StringBuilder sb, ConversionOptions options)
    {
        if (node.NodeType == HtmlNodeType.Comment) return;

        if (node.NodeType == HtmlNodeType.Text)
        {
            var decoded = HtmlEntity.DeEntitize(node.InnerText);
            var collapsed = CollapseWs().Replace(MarkdownCleaner.StripInvisibleAndNormalizeSpaces(decoded), " ");
            if (collapsed == " " && (sb.Length == 0 || sb[^1] == ' ' || sb[^1] == '\n')) return;
            sb.Append(collapsed);
            return;
        }

        if (node.NodeType != HtmlNodeType.Element) return;
        var tag = node.Name;
        if (IgnoredTags.Contains(tag)) return;

        if (tag.Equals("img", StringComparison.OrdinalIgnoreCase))
        {
            if (options.OmitImages) return;
            var alt = HtmlEntity.DeEntitize(node.GetAttributeValue("alt", "")).Trim();
            if (alt.Length > 0) sb.Append(alt);
            return;
        }

        if (tag.Equals("br", StringComparison.OrdinalIgnoreCase))
        {
            if (sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '\n') sb.Append(' ');
            return;
        }

        if (tag.Equals("code", StringComparison.OrdinalIgnoreCase))
        {
            var code = CollapseWs().Replace(HtmlEntity.DeEntitize(node.InnerText), " ").Trim();
            if (code.Length > 0)
            {
                sb.Append(code.Contains('`') ? $"`` {code} ``" : $"`{code}`");
            }
            return;
        }

        if (tag.Equals("a", StringComparison.OrdinalIgnoreCase))
        {
            var text = ExtractInline(node, options).Trim();
            var href = HtmlEntity.DeEntitize(node.GetAttributeValue("href", "")).Trim();
            if (text.Length == 0) return;
            if (href.Length > 0 &&
                !href.StartsWith('#') &&
                !href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(string.Equals(text, href, StringComparison.OrdinalIgnoreCase) ? href : $"[{text}]({href})");
            }
            else
            {
                sb.Append(text);
            }
            return;
        }

        var wrapper = tag.ToLowerInvariant() switch
        {
            "strong" or "b" => "**",
            "em" or "i" => "*",
            "s" or "del" or "strike" => "~~",
            _ => null,
        };

        var inner = ExtractInline(node, options);
        if (wrapper is null)
        {
            sb.Append(inner);
            return;
        }

        var trimmed = inner.Trim();
        if (trimmed.Length == 0)
        {
            sb.Append(inner);
            return;
        }

        if (inner.StartsWith(' ') && (sb.Length == 0 || sb[^1] != ' ')) sb.Append(' ');
        sb.Append(wrapper).Append(trimmed).Append(wrapper);
        if (inner.EndsWith(' ')) sb.Append(' ');
    }

    static string ExtractList(HtmlNode listNode, bool ordered, int depth, ConversionOptions options)
    {
        var lines = new List<string>();
        var indent = depth > 0 ? new string(' ', Math.Min(depth, 4) * 2) : string.Empty;
        var index = 1;

        foreach (var li in listNode.ChildNodes.Where(n => n.Name.Equals("li", StringComparison.OrdinalIgnoreCase)))
        {
            var textParts = new List<string>();
            var subLists = new List<string>();

            foreach (var child in li.ChildNodes)
            {
                if (child.Name.Equals("ul", StringComparison.OrdinalIgnoreCase))
                {
                    var sub = ExtractList(child, ordered: false, depth + 1, options);
                    if (sub.Length > 0) subLists.Add(sub);
                }
                else if (child.Name.Equals("ol", StringComparison.OrdinalIgnoreCase))
                {
                    var sub = ExtractList(child, ordered: true, depth + 1, options);
                    if (sub.Length > 0) subLists.Add(sub);
                }
                else
                {
                    var inlineSb = new StringBuilder();
                    AppendInlineNode(child, inlineSb, options);
                    var part = inlineSb.ToString().Trim();
                    if (part.Length > 0) textParts.Add(part);
                }
            }

            if (textParts.Count > 0)
            {
                var marker = ordered ? $"{index}. " : "- ";
                lines.Add(indent + marker + string.Join(' ', textParts));
                index++;
            }

            lines.AddRange(subLists);
        }

        return string.Join('\n', lines);
    }

    static IEnumerable<HtmlNode> EnumerateTableRows(HtmlNode container)
    {
        foreach (var child in container.ChildNodes)
        {
            if (child.NodeType != HtmlNodeType.Element) continue;
            if (child.Name.Equals("tr", StringComparison.OrdinalIgnoreCase))
            {
                yield return child;
            }
            else if (!child.Name.Equals("table", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var nestedRow in EnumerateTableRows(child))
                {
                    yield return nestedRow;
                }
            }
        }
    }

    static string ExtractTable(HtmlNode tableNode, ConversionOptions options)
    {
        var rows = new List<IReadOnlyList<string>>();

        foreach (var tr in EnumerateTableRows(tableNode))
        {

            var cells = new List<string>();
            foreach (var cell in tr.ChildNodes.Where(c =>
                         c.Name.Equals("th", StringComparison.OrdinalIgnoreCase) ||
                         c.Name.Equals("td", StringComparison.OrdinalIgnoreCase)))
            {
                cells.Add(ExtractInline(cell, options).Trim());
            }
            if (cells.Count > 0) rows.Add(cells);
        }

        return MarkdownCleaner.FormatTable(rows, options.CompactTables);
    }

    static string ExtractCodeLanguage(HtmlNode codeNode)
    {
        var cls = codeNode.GetAttributeValue("class", "");
        foreach (var token in cls.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith("language-", StringComparison.OrdinalIgnoreCase))
                return token["language-".Length..];
            if (token.StartsWith("lang-", StringComparison.OrdinalIgnoreCase))
                return token["lang-".Length..];
        }
        return string.Empty;
    }
}
