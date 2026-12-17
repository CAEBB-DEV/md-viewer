using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace MdViewer.Export;

internal sealed record MdInline(string Text, bool Bold = false, bool Italic = false, bool Strike = false, bool Code = false, string? LinkUrl = null);

internal abstract record MdBlock;
internal sealed record MdHeading(int Level, IReadOnlyList<MdInline> Inlines) : MdBlock;
internal sealed record MdParagraph(IReadOnlyList<MdInline> Inlines) : MdBlock;
internal sealed record MdListItem(IReadOnlyList<MdBlock> Blocks)
{
    public IReadOnlyList<MdInline> PrimaryInlines =>
        Blocks.OfType<MdParagraph>().FirstOrDefault()?.Inlines ?? [];

    public IEnumerable<MdList> NestedLists => Blocks.OfType<MdList>();
}
internal sealed record MdList(bool IsOrdered, int Start, IReadOnlyList<MdListItem> Items) : MdBlock;
internal sealed record MdQuote(IReadOnlyList<MdBlock> Blocks) : MdBlock;
internal sealed record MdCodeBlock(string Language, string Code) : MdBlock;
internal sealed record MdTable(IReadOnlyList<IReadOnlyList<IReadOnlyList<MdInline>>> Rows, bool HasHeader) : MdBlock;
internal sealed record MdThematicBreak : MdBlock;

internal sealed record SlideContent(string? Title, IReadOnlyList<MdBlock> BodyBlocks, string? Notes);
internal sealed record SheetData(string Name, IReadOnlyList<IReadOnlyList<string>> Rows, bool HasHeader);

/// <summary>
/// Convierte Markdown en un modelo intermedio reutilizable por todos los exportadores (PDF, DOCX, ODT, PPTX, XLSX, etc.).
/// </summary>
internal static class MarkdownDocModel
{
    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAdvancedExtensions()
        .UseAlertBlocks()
        .Build();

    public static IReadOnlyList<MdBlock> Parse(string markdown)
    {
        var doc = Markdig.Markdown.Parse(markdown ?? string.Empty, Pipeline);
        return ConvertBlocks(doc);
    }

    public static string ToPlainText(IReadOnlyList<MdInline> inlines)
    {
        if (inlines.Count == 0) return string.Empty;
        var sb = new StringBuilder();
        foreach (var inline in inlines)
        {
            sb.Append(inline.Text);
        }
        return sb.ToString();
    }

    public static IReadOnlyList<SlideContent> BuildSlides(IReadOnlyList<MdBlock> blocks, SlideSplitMode mode)
    {
        var rawGroups = new List<List<MdBlock>>();
        var current = new List<MdBlock>();

        foreach (var block in blocks)
        {
            if (block is MdThematicBreak)
            {
                if (current.Count > 0)
                {
                    rawGroups.Add(current);
                    current = [];
                }
                continue;
            }

            if (mode == SlideSplitMode.ByHeadings && block is MdHeading { Level: <= 2 } && current.Count > 0)
            {
                rawGroups.Add(current);
                current = [];
            }

            current.Add(block);
        }

        if (current.Count > 0) rawGroups.Add(current);

        var slides = new List<SlideContent>(rawGroups.Count);
        foreach (var group in rawGroups)
        {
            string? title = null;
            var body = new List<MdBlock>();
            var notesParts = new List<string>();

            foreach (var b in group)
            {
                if (title is null && b is MdHeading h)
                {
                    var text = ToPlainText(h.Inlines).Trim();
                    if (text.Length > 0)
                    {
                        title = text;
                        continue;
                    }
                }

                if (b is MdQuote q && TryExtractSlideNotes(q, out var noteText))
                {
                    if (noteText.Length > 0) notesParts.Add(noteText);
                    continue;
                }

                body.Add(b);
            }

            if (title is null && body.Count == 0 && notesParts.Count == 0) continue;
            var notes = notesParts.Count > 0 ? string.Join(' ', notesParts) : null;
            slides.Add(new SlideContent(title, body, notes));
        }

        return slides;
    }

    public static IReadOnlyList<SheetData> ExtractTablesOrSections(IReadOnlyList<MdBlock> blocks)
    {
        var sheets = new List<SheetData>();
        string? pendingHeading = null;
        var tableIndex = 0;

        foreach (var block in blocks)
        {
            if (block is MdHeading h)
            {
                var headingText = ToPlainText(h.Inlines).Trim();
                if (headingText.Length > 0) pendingHeading = headingText;
            }
            else if (block is MdTable table)
            {
                tableIndex++;
                var name = string.IsNullOrWhiteSpace(pendingHeading) ? $"Tabla {tableIndex}" : pendingHeading;
                pendingHeading = null;

                var rows = table.Rows
                    .Select(r => (IReadOnlyList<string>)r.Select(c => ToPlainText(c).Trim()).ToList())
                    .ToList();

                if (rows.Count > 0)
                {
                    sheets.Add(new SheetData(name, rows, table.HasHeader));
                }
            }
        }

        if (sheets.Count > 0) return sheets;

        // Si el documento no tiene tablas, exporta las secciones y bloques como tabla estructurada
        var fallbackRows = new List<IReadOnlyList<string>>
        {
            new[] { "Sección", "Tipo", "Contenido" },
        };
        var currentSection = string.Empty;

        foreach (var block in blocks)
        {
            switch (block)
            {
                case MdHeading h:
                    currentSection = ToPlainText(h.Inlines).Trim();
                    fallbackRows.Add([currentSection, $"Título H{h.Level}", currentSection]);
                    break;
                case MdParagraph p:
                    var pText = ToPlainText(p.Inlines).Trim();
                    if (pText.Length > 0) fallbackRows.Add([currentSection, "Párrafo", pText]);
                    break;
                case MdList list:
                    AppendListFallbackRows(list, currentSection, fallbackRows);
                    break;
                case MdQuote q:
                    var qText = ExtractQuotePlainText(q);
                    if (qText.Length > 0) fallbackRows.Add([currentSection, "Cita", qText]);
                    break;
                case MdCodeBlock code:
                    if (!string.IsNullOrWhiteSpace(code.Code))
                    {
                        var label = string.IsNullOrWhiteSpace(code.Language) ? "Código" : $"Código ({code.Language})";
                        fallbackRows.Add([currentSection, label, code.Code.TrimEnd()]);
                    }
                    break;
            }
        }

        return [new SheetData("Contenido", fallbackRows, HasHeader: true)];
    }

    public static string ExtractQuotePlainText(MdQuote quote)
    {
        var parts = new List<string>();
        foreach (var b in quote.Blocks)
        {
            switch (b)
            {
                case MdParagraph p:
                    var pt = ToPlainText(p.Inlines).Trim();
                    if (pt.Length > 0) parts.Add(pt);
                    break;
                case MdHeading h:
                    var ht = ToPlainText(h.Inlines).Trim();
                    if (ht.Length > 0) parts.Add(ht);
                    break;
                case MdCodeBlock c:
                    if (!string.IsNullOrWhiteSpace(c.Code)) parts.Add(c.Code.Trim());
                    break;
            }
        }
        return string.Join(' ', parts);
    }

    static void AppendListFallbackRows(MdList list, string section, List<IReadOnlyList<string>> rows)
    {
        foreach (var item in list.Items)
        {
            var text = ToPlainText(item.PrimaryInlines).Trim();
            if (text.Length > 0)
            {
                rows.Add([section, list.IsOrdered ? "Lista numerada" : "Lista", text]);
            }
            foreach (var nested in item.NestedLists)
            {
                AppendListFallbackRows(nested, section, rows);
            }
        }
    }

    static readonly string[] NotePrefixes = ["Notas:", "Nota:", "Notes:", "Note:"];

    static bool TryExtractSlideNotes(MdQuote quote, out string notes)
    {
        var text = ExtractQuotePlainText(quote);
        foreach (var prefix in NotePrefixes)
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                notes = text[prefix.Length..].Trim();
                return true;
            }
        }
        notes = string.Empty;
        return false;
    }

    static List<MdBlock> ConvertBlocks(ContainerBlock container)
    {
        var result = new List<MdBlock>();

        foreach (var block in container)
        {
            switch (block)
            {
                case HeadingBlock h:
                    var hInlines = ConvertInlines(h.Inline);
                    if (hInlines.Count > 0) result.Add(new MdHeading(Math.Clamp(h.Level, 1, 6), hInlines));
                    break;

                case ParagraphBlock p:
                    var pInlines = ConvertInlines(p.Inline);
                    if (pInlines.Count > 0) result.Add(new MdParagraph(pInlines));
                    break;

                case ListBlock list:
                    var items = new List<MdListItem>();
                    foreach (var li in list.OfType<ListItemBlock>())
                    {
                        var sub = ConvertBlocks(li);
                        if (sub.Count > 0) items.Add(new MdListItem(sub));
                    }
                    if (items.Count > 0)
                    {
                        var start = int.TryParse(list.OrderedStart, out var s) ? Math.Max(1, s) : 1;
                        result.Add(new MdList(list.IsOrdered, start, items));
                    }
                    break;

                case QuoteBlock quote:
                    var qBlocks = ConvertBlocks(quote);
                    if (qBlocks.Count > 0) result.Add(new MdQuote(qBlocks));
                    break;

                case CodeBlock codeBlock:
                    var lang = (codeBlock as FencedCodeBlock)?.Info?.Trim() ?? string.Empty;
                    var code = codeBlock.Lines.ToString().TrimEnd('\r', '\n');
                    result.Add(new MdCodeBlock(lang, code));
                    break;

                case Table table:
                    var rows = new List<IReadOnlyList<IReadOnlyList<MdInline>>>();
                    var hasHeader = false;
                    foreach (var row in table.OfType<TableRow>())
                    {
                        if (row.IsHeader) hasHeader = true;
                        var cells = new List<IReadOnlyList<MdInline>>();
                        foreach (var cell in row.OfType<TableCell>())
                        {
                            var cellInlines = new List<MdInline>();
                            foreach (var child in cell)
                            {
                                if (child is ParagraphBlock cp)
                                {
                                    if (cellInlines.Count > 0) cellInlines.Add(new MdInline(" "));
                                    cellInlines.AddRange(ConvertInlines(cp.Inline));
                                }
                            }
                            cells.Add(MergeInlines(cellInlines));
                        }
                        rows.Add(cells);
                    }
                    if (rows.Count > 0) result.Add(new MdTable(rows, hasHeader));
                    break;

                case ThematicBreakBlock:
                    result.Add(new MdThematicBreak());
                    break;

                case ContainerBlock nested when block is not HtmlBlock:
                    result.AddRange(ConvertBlocks(nested));
                    break;
            }
        }

        return result;
    }

    static IReadOnlyList<MdInline> ConvertInlines(ContainerInline? container)
    {
        if (container is null) return [];
        var list = new List<MdInline>();
        AppendInlines(container, list, bold: false, italic: false, strike: false, linkUrl: null);
        return MergeInlines(list);
    }

    static void AppendInlines(
        ContainerInline container,
        List<MdInline> output,
        bool bold,
        bool italic,
        bool strike,
        string? linkUrl)
    {
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline lit:
                    var text = lit.Content.ToString();
                    if (text.Length > 0) output.Add(new MdInline(text, bold, italic, strike, false, linkUrl));
                    break;

                case HtmlEntityInline entity:
                    var decoded = entity.Transcoded.ToString();
                    if (decoded.Length > 0) output.Add(new MdInline(decoded, bold, italic, strike, false, linkUrl));
                    break;

                case CodeInline code:
                    if (code.Content.Length > 0) output.Add(new MdInline(code.Content, bold, italic, strike, true, linkUrl));
                    break;

                case LineBreakInline lb:
                    output.Add(new MdInline(lb.IsHard ? "\n" : " ", bold, italic, strike, false, linkUrl));
                    break;

                case TaskList task:
                    output.Add(new MdInline(task.Checked ? "[x] " : "[ ] ", bold, italic, strike, false, linkUrl));
                    break;

                case AutolinkInline auto:
                    output.Add(new MdInline(auto.Url, bold, italic, strike, false, auto.Url));
                    break;

                case LinkInline link:
                    if (link.IsImage)
                    {
                        var alt = ExtractSimpleInlineText(link);
                        if (!string.IsNullOrWhiteSpace(alt))
                        {
                            output.Add(new MdInline($"[{alt}]", bold, italic, strike, false, link.Url));
                        }
                    }
                    else
                    {
                        var url = string.IsNullOrWhiteSpace(link.Url) ? linkUrl : link.Url;
                        AppendInlines(link, output, bold, italic, strike, url);
                    }
                    break;

                case EmphasisInline emph:
                    var nextBold = bold || (emph.DelimiterChar is '*' or '_' && emph.DelimiterCount >= 2);
                    var nextItalic = italic || (emph.DelimiterChar is '*' or '_' && emph.DelimiterCount % 2 == 1);
                    var nextStrike = strike || (emph.DelimiterChar == '~' && emph.DelimiterCount >= 2);
                    AppendInlines(emph, output, nextBold, nextItalic, nextStrike, linkUrl);
                    break;

                case ContainerInline nested:
                    AppendInlines(nested, output, bold, italic, strike, linkUrl);
                    break;
            }
        }
    }

    static string ExtractSimpleInlineText(ContainerInline container)
    {
        var sb = new StringBuilder();
        foreach (var item in container)
        {
            if (item is LiteralInline l) sb.Append(l.Content.ToString());
            else if (item is ContainerInline c) sb.Append(ExtractSimpleInlineText(c));
        }
        return sb.ToString();
    }

    static List<MdInline> MergeInlines(List<MdInline> source)
    {
        if (source.Count <= 1) return source;
        var merged = new List<MdInline>(source.Count);
        var groupText = new StringBuilder();
        MdInline? current = null;

        void Flush()
        {
            if (current is null) return;
            merged.Add(groupText.Length == current.Text.Length ? current : current with { Text = groupText.ToString() });
            groupText.Clear();
            current = null;
        }

        foreach (var item in source)
        {
            if (current is not null &&
                current.Bold == item.Bold &&
                current.Italic == item.Italic &&
                current.Strike == item.Strike &&
                current.Code == item.Code &&
                string.Equals(current.LinkUrl, item.LinkUrl, StringComparison.Ordinal))
            {
                groupText.Append(item.Text);
            }
            else
            {
                Flush();
                current = item;
                groupText.Append(item.Text);
            }
        }

        Flush();
        return merged;
    }
}
