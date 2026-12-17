using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace MdViewer.Conversion;

/// <summary>
/// Convierte presentaciones PowerPoint OpenXML (.pptx) a Markdown compacto por diapositiva.
/// </summary>
public static class PptxConverter
{
    sealed record SlideSegment(string Text, bool Bold, bool Italic, string? LinkUrl);

    public static string Convert(string filePath, ConversionOptions options, List<string> warnings)
    {
        using var fs = File.OpenRead(filePath);
        return Convert(fs, options, warnings);
    }

    public static string Convert(Stream stream, ConversionOptions options, List<string> warnings)
    {
        PresentationDocument doc;
        try
        {
            doc = PresentationDocument.Open(stream, false);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"No se pudo abrir la presentación (.pptx): {ex.Message}", ex);
        }

        using (doc)
        {
            var presPart = doc.PresentationPart;
            var slideIds = presPart?.Presentation?.SlideIdList?.Elements<P.SlideId>().ToList();
            if (presPart is null || slideIds is null || slideIds.Count == 0)
            {
                warnings.Add("La presentación no contiene diapositivas.");
                return string.Empty;
            }

            var sb = new StringBuilder();
            var slideNum = 0;

            foreach (var slideId in slideIds)
            {
                slideNum++;
                if (slideId.RelationshipId?.Value is not { } relId) continue;
                if (presPart.GetPartById(relId) is not SlidePart slidePart) continue;

                var hyperlinks = slidePart.HyperlinkRelationships
                    .ToDictionary(r => r.Id, r => r.Uri?.ToString() ?? string.Empty, StringComparer.Ordinal);

                string? title = null;
                var bodyBlocks = new List<string>();

                var shapeTree = slidePart.Slide?.CommonSlideData?.ShapeTree;
                if (shapeTree is not null)
                {
                    CollectShapes(shapeTree, hyperlinks, options, ref title, bodyBlocks);
                }

                var notesText = options.IncludeSlideNotes ? ExtractNotes(slidePart) : string.Empty;

                if (options.CompactWhitespace && title is null && bodyBlocks.Count == 0 && notesText.Length == 0)
                {
                    continue;
                }

                if (sb.Length > 0) sb.Append("\n\n");

                sb.Append("## Diapositiva ").Append(slideNum);
                if (!string.IsNullOrWhiteSpace(title))
                {
                    sb.Append(": ").Append(title);
                }

                foreach (var block in bodyBlocks)
                {
                    sb.Append("\n\n").Append(block);
                }

                if (notesText.Length > 0)
                {
                    sb.Append("\n\n> **Notas:** ").Append(notesText);
                }
            }

            if (sb.Length == 0)
            {
                warnings.Add("La presentación no contiene texto extraíble.");
            }

            return sb.ToString();
        }
    }

    static void CollectShapes(
        OpenXmlElement container,
        Dictionary<string, string> hyperlinks,
        ConversionOptions options,
        ref string? title,
        List<string> bodyBlocks)
    {
        foreach (var child in container.ChildElements)
        {
            switch (child)
            {
                case P.Shape shape:
                {
                    var ph = shape.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.PlaceholderShape?.Type?.Value;
                    if (ph == P.PlaceholderValues.SlideNumber ||
                        ph == P.PlaceholderValues.DateAndTime ||
                        ph == P.PlaceholderValues.Footer)
                    {
                        continue;
                    }

                    var isTitle = ph == P.PlaceholderValues.Title || ph == P.PlaceholderValues.CenteredTitle;
                    var textBody = shape.TextBody;
                    if (textBody is null) continue;

                    if (isTitle && title is null)
                    {
                        var titleText = ExtractPlainText(textBody);
                        if (titleText.Length > 0)
                        {
                            title = titleText;
                            continue;
                        }
                    }

                    var block = ExtractShapeBody(textBody, hyperlinks);
                    if (block.Length > 0) bodyBlocks.Add(block);
                    break;
                }

                case P.GraphicFrame frame:
                {
                    var table = frame.Descendants<A.Table>().FirstOrDefault();
                    if (table is not null)
                    {
                        var tableMd = ExtractTable(table, hyperlinks, options.CompactTables);
                        if (tableMd.Length > 0) bodyBlocks.Add(tableMd);
                    }
                    break;
                }

                case P.GroupShape group:
                    CollectShapes(group, hyperlinks, options, ref title, bodyBlocks);
                    break;
            }
        }
    }

    static string ExtractPlainText(OpenXmlElement textBody)
    {
        var parts = new List<string>();
        foreach (var para in textBody.Elements<A.Paragraph>())
        {
            var segments = CollectSegments(para, null);
            var text = RenderSegments(segments, allowFormatting: false).Trim();
            if (text.Length > 0) parts.Add(text);
        }
        return string.Join(' ', parts);
    }

    static string ExtractShapeBody(OpenXmlElement textBody, Dictionary<string, string> hyperlinks)
    {
        var lines = new List<string>();
        var listLines = new List<bool>();

        foreach (var para in textBody.Elements<A.Paragraph>())
        {
            var segments = CollectSegments(para, hyperlinks);
            var text = RenderSegments(segments, allowFormatting: true).Trim();
            if (text.Length == 0) continue;

            var pPr = para.ParagraphProperties;
            var level = pPr?.Level?.Value ?? 0;
            var hasNoBullet = pPr?.GetFirstChild<A.NoBullet>() is not null;
            var hasBullet = !hasNoBullet &&
                            (level > 0 ||
                             pPr?.GetFirstChild<A.CharacterBullet>() is not null ||
                             pPr?.GetFirstChild<A.AutoNumberedBullet>() is not null ||
                             pPr?.GetFirstChild<A.PictureBullet>() is not null);

            if (hasBullet)
            {
                var indent = level > 0 ? new string(' ', Math.Min(level, 4) * 2) : string.Empty;
                var isOrdered = pPr?.GetFirstChild<A.AutoNumberedBullet>() is not null;
                lines.Add(indent + (isOrdered ? "1. " : "- ") + text);
                listLines.Add(true);
            }
            else
            {
                lines.Add(text);
                listLines.Add(false);
            }
        }

        if (lines.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(listLines[i] && listLines[i - 1] ? "\n" : "\n\n");
            }
            sb.Append(lines[i]);
        }
        return sb.ToString();
    }

    static List<SlideSegment> CollectSegments(A.Paragraph para, Dictionary<string, string>? hyperlinks)
    {
        var list = new List<SlideSegment>();
        foreach (var child in para.ChildElements)
        {
            switch (child)
            {
                case A.Run run:
                    var rPr = run.RunProperties;
                    var bold = rPr?.Bold?.Value == true;
                    var italic = rPr?.Italic?.Value == true;
                    string? url = null;
                    var linkId = rPr?.GetFirstChild<A.HyperlinkOnClick>()?.Id?.Value;
                    if (!string.IsNullOrEmpty(linkId) && hyperlinks is not null && hyperlinks.TryGetValue(linkId, out var resolved))
                    {
                        url = resolved;
                    }
                    var text = MarkdownCleaner.StripInvisibleAndNormalizeSpaces(run.Text?.Text ?? string.Empty);
                    if (text.Length > 0) list.Add(new SlideSegment(text, bold, italic, url));
                    break;

                case A.Field field:
                    var fieldText = MarkdownCleaner.StripInvisibleAndNormalizeSpaces(field.Text?.Text ?? string.Empty);
                    if (fieldText.Length > 0) list.Add(new SlideSegment(fieldText, false, false, null));
                    break;

                case A.Break:
                    list.Add(new SlideSegment(" ", false, false, null));
                    break;
            }
        }
        return list;
    }

    static string RenderSegments(List<SlideSegment> segments, bool allowFormatting)
    {
        if (segments.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        var groupText = new StringBuilder();
        SlideSegment? current = null;

        void FlushGroup()
        {
            if (current is null) return;
            var text = groupText.ToString();
            groupText.Clear();

            if (string.IsNullOrWhiteSpace(text))
            {
                sb.Append(text);
                current = null;
                return;
            }

            var leadLen = 0;
            while (leadLen < text.Length && text[leadLen] == ' ') leadLen++;
            var trailLen = 0;
            while (trailLen < text.Length - leadLen && text[^(trailLen + 1)] == ' ') trailLen++;

            var lead = leadLen > 0 ? text[..leadLen] : string.Empty;
            var trail = trailLen > 0 ? text[^trailLen..] : string.Empty;
            var core = text[leadLen..(text.Length - trailLen)];

            if (current.Bold && current.Italic) core = $"***{core}***";
            else if (current.Bold) core = $"**{core}**";
            else if (current.Italic) core = $"*{core}*";

            if (!string.IsNullOrWhiteSpace(current.LinkUrl))
            {
                core = string.Equals(core, current.LinkUrl, StringComparison.OrdinalIgnoreCase)
                    ? current.LinkUrl
                    : $"[{core}]({current.LinkUrl})";
            }

            sb.Append(lead).Append(core).Append(trail);
            current = null;
        }

        foreach (var seg in segments)
        {
            var norm = allowFormatting ? seg : seg with { Bold = false, Italic = false };
            if (current is not null &&
                current.Bold == norm.Bold &&
                current.Italic == norm.Italic &&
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

    static string ExtractTable(A.Table table, Dictionary<string, string> hyperlinks, bool compact)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var row in table.Elements<A.TableRow>())
        {
            var cells = new List<string>();
            foreach (var cell in row.Elements<A.TableCell>())
            {
                var cellParts = new List<string>();
                if (cell.TextBody is not null)
                {
                    foreach (var para in cell.TextBody.Elements<A.Paragraph>())
                    {
                        var text = RenderSegments(CollectSegments(para, hyperlinks), allowFormatting: false).Trim();
                        if (text.Length > 0) cellParts.Add(text);
                    }
                }
                cells.Add(string.Join(' ', cellParts));
            }
            rows.Add(cells);
        }
        return MarkdownCleaner.FormatTable(rows, compact);
    }

    static string ExtractNotes(SlidePart slidePart)
    {
        var notesTree = slidePart.NotesSlidePart?.NotesSlide?.CommonSlideData?.ShapeTree;
        if (notesTree is null) return string.Empty;

        var parts = new List<string>();
        foreach (var shape in notesTree.Elements<P.Shape>())
        {
            var ph = shape.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.PlaceholderShape?.Type?.Value;
            if (ph == P.PlaceholderValues.SlideNumber || ph == P.PlaceholderValues.SlideImage) continue;
            if (shape.TextBody is null) continue;

            var text = ExtractPlainText(shape.TextBody);
            if (text.Length > 0) parts.Add(text);
        }

        return string.Join(' ', parts);
    }
}
