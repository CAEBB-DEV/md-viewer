using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace MdViewer.Conversion;

/// <summary>
/// Convierte documentos Word OpenXML (.docx) a Markdown limpio y compacto sin etiquetas HTML.
/// </summary>
public static partial class DocxConverter
{
    sealed record StyleMeta(int HeadingLevel, bool IsQuote, bool IsCode);

    sealed record InlineSegment(string Text, bool Bold, bool Italic, bool Strike, bool Code, string? LinkUrl);

    [GeneratedRegex(@"^(?:heading|t[ií]tulo|ttulo)\s*([1-6])$", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingStyleRegex();

    public static string Convert(string filePath, ConversionOptions options, List<string> warnings)
    {
        using var fs = File.OpenRead(filePath);
        return Convert(fs, options, warnings);
    }

    public static string Convert(Stream stream, ConversionOptions options, List<string> warnings)
    {
        WordprocessingDocument doc;
        try
        {
            doc = WordprocessingDocument.Open(stream, false);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"No se pudo abrir el documento Word (.docx): {ex.Message}", ex);
        }

        using (doc)
        {
            var mainPart = doc.MainDocumentPart;
            var body = mainPart?.Document?.Body;
            if (body is null)
            {
                warnings.Add("El documento Word no contiene texto.");
                return string.Empty;
            }

            var styles = BuildStyleMap(mainPart!);
            var numbering = BuildNumberingMap(mainPart!);
            var hyperlinks = mainPart!.HyperlinkRelationships
                .ToDictionary(r => r.Id, r => r.Uri?.ToString() ?? string.Empty, StringComparer.Ordinal);

            var sb = new StringBuilder();
            var previousWasList = false;

            foreach (var child in body.ChildElements)
            {
                if (child is Paragraph para)
                {
                    var line = ConvertParagraph(para, styles, numbering, hyperlinks, options, out var isList, out var isCodeBlock);
                    if (line.Length == 0)
                    {
                        previousWasList = false;
                        continue;
                    }

                    if (sb.Length > 0)
                    {
                        sb.Append(isList && previousWasList ? "\n" : "\n\n");
                    }

                    sb.Append(isCodeBlock ? $"```\n{line}\n```" : line);
                    previousWasList = isList;
                }
                else if (child is Table table)
                {
                    var tableMd = ConvertTable(table, hyperlinks, options);
                    if (tableMd.Length == 0) continue;

                    if (sb.Length > 0) sb.Append("\n\n");
                    sb.Append(tableMd);
                    previousWasList = false;
                }
            }

            return sb.ToString();
        }
    }

    static Dictionary<string, StyleMeta> BuildStyleMap(MainDocumentPart mainPart)
    {
        var map = new Dictionary<string, StyleMeta>(StringComparer.OrdinalIgnoreCase);
        var stylesPart = mainPart.StyleDefinitionsPart?.Styles;
        if (stylesPart is null) return map;

        foreach (var style in stylesPart.Elements<Style>())
        {
            var id = style.StyleId?.Value;
            if (string.IsNullOrEmpty(id)) continue;

            var name = style.StyleName?.Val?.Value ?? id;
            var headingLevel = DetectHeadingFromName(id) ?? DetectHeadingFromName(name) ?? 0;

            var outlineVal = style.StyleParagraphProperties?.OutlineLevel?.Val?.Value;
            if (headingLevel == 0 && outlineVal is >= 0 and <= 5)
            {
                headingLevel = outlineVal.Value + 1;
            }

            var isQuote = name.Contains("Quote", StringComparison.OrdinalIgnoreCase) ||
                          name.Contains("Cita", StringComparison.OrdinalIgnoreCase) ||
                          id.Contains("Quote", StringComparison.OrdinalIgnoreCase);

            var isCode = name.Contains("Code", StringComparison.OrdinalIgnoreCase) ||
                         id.Contains("Code", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("Código", StringComparison.OrdinalIgnoreCase);

            if (headingLevel > 0 || isQuote || isCode)
            {
                map[id] = new StyleMeta(headingLevel, isQuote, isCode);
            }
        }

        return map;
    }

    static int? DetectHeadingFromName(string value)
    {
        var match = HeadingStyleRegex().Match(value.Trim());
        if (match.Success && int.TryParse(match.Groups[1].Value, out var lvl)) return lvl;

        if (value.Equals("Title", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("Título", StringComparison.OrdinalIgnoreCase))
            return 1;

        if (value.Equals("Subtitle", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("Subtítulo", StringComparison.OrdinalIgnoreCase))
            return 2;

        if (value.Length > 0 &&
            (value.StartsWith("Ttulo", StringComparison.OrdinalIgnoreCase) ||
             value.StartsWith("Heading", StringComparison.OrdinalIgnoreCase)))
        {
            var last = value[^1];
            if (last is >= '1' and <= '6') return last - '0';
        }

        return null;
    }

    static Dictionary<(int NumId, int Level), bool> BuildNumberingMap(MainDocumentPart mainPart)
    {
        var result = new Dictionary<(int, int), bool>();
        var numbering = mainPart.NumberingDefinitionsPart?.Numbering;
        if (numbering is null) return result;

        var abstractFormats = new Dictionary<int, Dictionary<int, bool>>();
        foreach (var abs in numbering.Elements<AbstractNum>())
        {
            if (abs.AbstractNumberId?.Value is not { } absId) continue;
            var levels = new Dictionary<int, bool>();
            foreach (var lvl in abs.Elements<Level>())
            {
                if (lvl.LevelIndex?.Value is not { } lvlIdx) continue;
                var fmt = lvl.NumberingFormat?.Val?.Value;
                var isOrdered = fmt is not null && fmt != NumberFormatValues.Bullet && fmt != NumberFormatValues.None;
                levels[lvlIdx] = isOrdered;
            }
            abstractFormats[absId] = levels;
        }

        foreach (var inst in numbering.Elements<NumberingInstance>())
        {
            if (inst.NumberID?.Value is not { } numId) continue;
            if (inst.AbstractNumId?.Val?.Value is not { } absId) continue;
            if (!abstractFormats.TryGetValue(absId, out var levels)) continue;

            foreach (var (lvlIdx, isOrdered) in levels)
            {
                result[(numId, lvlIdx)] = isOrdered;
            }
        }

        return result;
    }

    static string ConvertParagraph(
        Paragraph para,
        Dictionary<string, StyleMeta> styles,
        Dictionary<(int NumId, int Level), bool> numbering,
        Dictionary<string, string> hyperlinks,
        ConversionOptions options,
        out bool isList,
        out bool isCodeBlock)
    {
        isList = false;
        isCodeBlock = false;

        var pPr = para.ParagraphProperties;
        var styleId = pPr?.ParagraphStyleId?.Val?.Value;
        StyleMeta? meta = null;
        if (!string.IsNullOrEmpty(styleId))
        {
            styles.TryGetValue(styleId, out meta);
        }

        var headingLevel = meta?.HeadingLevel ?? 0;
        if (headingLevel == 0 && pPr?.OutlineLevel?.Val?.Value is >= 0 and <= 5)
        {
            headingLevel = pPr.OutlineLevel.Val.Value + 1;
        }

        isCodeBlock = meta?.IsCode == true;
        var segments = new List<InlineSegment>();
        CollectParagraphSegments(para, hyperlinks, options, segments);

        var content = RenderSegments(segments, allowFormatting: headingLevel == 0 && !isCodeBlock).Trim();
        if (content.Length == 0) return string.Empty;

        if (headingLevel > 0)
        {
            return $"{new string('#', Math.Clamp(headingLevel, 1, 6))} {content}";
        }

        if (pPr?.NumberingProperties is { } numPr)
        {
            var ilvl = Math.Clamp(numPr.NumberingLevelReference?.Val?.Value ?? 0, 0, 5);
            var numId = numPr.NumberingId?.Val?.Value ?? 0;
            var isOrdered = numbering.TryGetValue((numId, ilvl), out var ord) && ord;
            isList = true;
            var indent = ilvl > 0 ? new string(' ', ilvl * 2) : string.Empty;
            var marker = isOrdered ? "1. " : "- ";
            return indent + marker + content;
        }

        if (meta?.IsQuote == true)
        {
            return "> " + content;
        }

        return content;
    }

    static void CollectParagraphSegments(
        OpenXmlElement container,
        Dictionary<string, string> hyperlinks,
        ConversionOptions options,
        List<InlineSegment> segments,
        string? activeLink = null)
    {
        foreach (var node in container.ChildElements)
        {
            switch (node)
            {
                case DeletedRun:
                case ProofError:
                case BookmarkStart:
                case BookmarkEnd:
                case ParagraphProperties:
                    break;

                case InsertedRun inserted:
                    CollectParagraphSegments(inserted, hyperlinks, options, segments, activeLink);
                    break;

                case Hyperlink link:
                    string? url = activeLink;
                    if (!string.IsNullOrEmpty(link.Id?.Value) &&
                        hyperlinks.TryGetValue(link.Id.Value, out var resolved) &&
                        !string.IsNullOrWhiteSpace(resolved))
                    {
                        url = resolved;
                    }
                    CollectParagraphSegments(link, hyperlinks, options, segments, url);
                    break;

                case Run run:
                    ExtractRunSegments(run, options, segments, activeLink);
                    break;

                default:
                    if (node.HasChildren)
                    {
                        CollectParagraphSegments(node, hyperlinks, options, segments, activeLink);
                    }
                    break;
            }
        }
    }

    static void ExtractRunSegments(Run run, ConversionOptions options, List<InlineSegment> segments, string? linkUrl)
    {
        var rPr = run.RunProperties;
        var bold = IsOn(rPr?.Bold);
        var italic = IsOn(rPr?.Italic);
        var strike = IsOn(rPr?.Strike) || IsOn(rPr?.DoubleStrike);
        var fontName = rPr?.RunFonts?.Ascii?.Value ?? rPr?.RunFonts?.HighAnsi?.Value;
        var code = !string.IsNullOrEmpty(fontName) &&
                   (fontName.Contains("Mono", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("Consolas", StringComparison.OrdinalIgnoreCase) ||
                    fontName.Contains("Courier", StringComparison.OrdinalIgnoreCase));

        var sb = new StringBuilder();
        foreach (var child in run.ChildElements)
        {
            switch (child)
            {
                case Text t:
                    sb.Append(t.Text);
                    break;
                case TabChar:
                    sb.Append(' ');
                    break;
                case Break:
                    sb.Append(' ');
                    break;
                case Drawing when options.OmitImages:
                case Picture when options.OmitImages:
                    break;
            }
        }

        var text = MarkdownCleaner.StripInvisibleAndNormalizeSpaces(sb.ToString());
        if (text.Length == 0) return;

        segments.Add(new InlineSegment(text, bold, italic, strike, code, linkUrl));
    }

    static bool IsOn(OnOffType? prop) =>
        prop is not null && (prop.Val is null || prop.Val.Value);

    static string RenderSegments(List<InlineSegment> segments, bool allowFormatting)
    {
        if (segments.Count == 0) return string.Empty;

        // Agrupa segmentos contiguos con idéntico estilo para evitar "**a****b**"
        var sb = new StringBuilder();
        var groupText = new StringBuilder();
        InlineSegment? current = null;

        void FlushGroup()
        {
            if (current is null) return;
            sb.Append(FormatSegment(current with { Text = groupText.ToString() }));
            groupText.Clear();
            current = null;
        }

        foreach (var seg in segments)
        {
            var norm = allowFormatting
                ? seg
                : seg with { Bold = false, Italic = false, Strike = false, Code = false };

            if (current is not null &&
                current.Bold == norm.Bold &&
                current.Italic == norm.Italic &&
                current.Strike == norm.Strike &&
                current.Code == norm.Code &&
                string.Equals(current.LinkUrl, norm.LinkUrl, StringComparison.Ordinal))
            {
                groupText.Append(norm.Text);
            }
            else
            {
                FlushGroup();
                current = norm;
                groupText.Append(norm.Text);
            }
        }

        FlushGroup();
        return sb.ToString();
    }

    static string FormatSegment(InlineSegment seg)
    {
        var text = seg.Text;
        if (string.IsNullOrWhiteSpace(text)) return text;

        // Conserva espacios extremos fuera de los marcadores (**texto** en lugar de ** texto **)
        var leadLen = 0;
        while (leadLen < text.Length && text[leadLen] == ' ') leadLen++;
        var trailLen = 0;
        while (trailLen < text.Length - leadLen && text[^(trailLen + 1)] == ' ') trailLen++;

        var lead = leadLen > 0 ? text[..leadLen] : string.Empty;
        var trail = trailLen > 0 ? text[^trailLen..] : string.Empty;
        var core = text[leadLen..(text.Length - trailLen)];

        if (seg.Code)
        {
            core = core.Contains('`') ? $"`` {core} ``" : $"`{core}`";
        }
        else
        {
            if (seg.Bold && seg.Italic) core = $"***{core}***";
            else if (seg.Bold) core = $"**{core}**";
            else if (seg.Italic) core = $"*{core}*";

            if (seg.Strike) core = $"~~{core}~~";
        }

        if (!string.IsNullOrWhiteSpace(seg.LinkUrl))
        {
            core = string.Equals(core, seg.LinkUrl, StringComparison.OrdinalIgnoreCase)
                ? seg.LinkUrl
                : $"[{core}]({seg.LinkUrl})";
        }

        return lead + core + trail;
    }

    static string ConvertTable(Table table, Dictionary<string, string> hyperlinks, ConversionOptions options)
    {
        var rows = new List<IReadOnlyList<string>>();

        foreach (var row in table.Elements<TableRow>())
        {
            var cells = new List<string>();
            foreach (var cell in row.Elements<TableCell>())
            {
                var cellParts = new List<string>();
                foreach (var para in cell.Elements<Paragraph>())
                {
                    var segments = new List<InlineSegment>();
                    CollectParagraphSegments(para, hyperlinks, options, segments);
                    var text = RenderSegments(segments, allowFormatting: false).Trim();
                    if (text.Length > 0) cellParts.Add(text);
                }
                cells.Add(string.Join(' ', cellParts));
            }
            rows.Add(cells);
        }

        return MarkdownCleaner.FormatTable(rows, options.CompactTables);
    }
}
