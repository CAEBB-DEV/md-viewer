using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SkiaSharp;

namespace MdViewer.Export;

/// <summary>
/// Exporta el modelo Markdown a PDF vectorial paginado usando SkiaSharp.SKDocument.CreatePdf.
/// </summary>
internal static class PdfExporter
{
    const float PageWidth = 595f;   // A4 vertical en puntos (72 dpi)
    const float PageHeight = 842f;
    const float Margin = 48f;
    const float ContentWidth = PageWidth - Margin * 2;
    const float BottomLimit = PageHeight - Margin;

    sealed record StyledRun(string Text, SKFont Font, SKColor Color, bool IsCode, bool Strike, float Width);
    sealed record WrappedLine(List<StyledRun> Runs, float Height, float BaselineOffset);

    sealed class PdfTheme : IDisposable
    {
        public SKColor Background { get; }
        public SKColor Foreground { get; }
        public SKColor Muted { get; }
        public SKColor Border { get; }
        public SKColor SubtleBg { get; }
        public SKColor CodeBg { get; }
        public SKColor Link { get; }

        public SKTypeface SansRegular { get; }
        public SKTypeface SansBold { get; }
        public SKTypeface SansItalic { get; }
        public SKTypeface SansBoldItalic { get; }
        public SKTypeface MonoRegular { get; }

        public SKPaint TextPaint { get; } = new() { IsAntialias = true };
        public SKPaint CodeBgPaint { get; }
        public SKPaint SubtleBgPaint { get; }
        public SKPaint StrikePaint { get; } = new() { StrokeWidth = 0.8f };
        public SKPaint ThinBorderPaint { get; }

        readonly Dictionary<(float Size, bool Bold, bool Italic, bool Mono), SKFont> _fonts = [];

        public PdfTheme(bool dark)
        {
            if (dark)
            {
                Background = new SKColor(0x20, 0x20, 0x20);
                Foreground = new SKColor(0xD1, 0xD7, 0xE0);
                Muted = new SKColor(0x91, 0x98, 0xA1);
                Border = new SKColor(0x45, 0x45, 0x45);
                SubtleBg = new SKColor(0x2A, 0x2A, 0x2A);
                CodeBg = new SKColor(0x33, 0x33, 0x33);
                Link = new SKColor(0x44, 0x93, 0xF8);
            }
            else
            {
                Background = SKColors.White;
                Foreground = new SKColor(0x1F, 0x23, 0x28);
                Muted = new SKColor(0x59, 0x63, 0x6E);
                Border = new SKColor(0xD0, 0xD7, 0xDE);
                SubtleBg = new SKColor(0xF6, 0xF8, 0xFA);
                CodeBg = new SKColor(0xEF, 0xF1, 0xF3);
                Link = new SKColor(0x09, 0x69, 0xDA);
            }

            SansRegular = ResolveTypeface(SKFontStyle.Normal, "Segoe UI", "DejaVu Sans", "Liberation Sans", "Noto Sans", "Arial");
            SansBold = ResolveTypeface(SKFontStyle.Bold, "Segoe UI", "DejaVu Sans", "Liberation Sans", "Noto Sans", "Arial");
            SansItalic = ResolveTypeface(SKFontStyle.Italic, "Segoe UI", "DejaVu Sans", "Liberation Sans", "Noto Sans", "Arial");
            SansBoldItalic = ResolveTypeface(SKFontStyle.BoldItalic, "Segoe UI", "DejaVu Sans", "Liberation Sans", "Noto Sans", "Arial");
            MonoRegular = ResolveTypeface(SKFontStyle.Normal, "Cascadia Mono", "DejaVu Sans Mono", "Liberation Mono", "Consolas", "monospace");

            CodeBgPaint = new SKPaint { Color = CodeBg };
            SubtleBgPaint = new SKPaint { Color = SubtleBg };
            ThinBorderPaint = new SKPaint { Color = Border, Style = SKPaintStyle.Stroke, StrokeWidth = 0.7f };
        }

        public SKFont GetFont(float size, bool bold = false, bool italic = false, bool mono = false)
        {
            var key = (size, bold, italic, mono);
            if (_fonts.TryGetValue(key, out var cached)) return cached;

            var tf = mono ? MonoRegular
                : (bold && italic) ? SansBoldItalic
                : bold ? SansBold
                : italic ? SansItalic
                : SansRegular;
            var created = new SKFont(tf, size) { Subpixel = true };
            _fonts[key] = created;
            return created;
        }

        static SKTypeface ResolveTypeface(SKFontStyle style, params string[] families)
        {
            foreach (var family in families)
            {
                var tf = SKTypeface.FromFamilyName(family, style);
                if (tf is not null) return tf;
            }
            return SKTypeface.FromFamilyName(null, style) ?? SKTypeface.Default;
        }

        public void Dispose()
        {
            foreach (var font in _fonts.Values) font.Dispose();
            _fonts.Clear();

            TextPaint.Dispose();
            CodeBgPaint.Dispose();
            SubtleBgPaint.Dispose();
            StrikePaint.Dispose();
            ThinBorderPaint.Dispose();

            SansRegular.Dispose();
            SansBold.Dispose();
            SansItalic.Dispose();
            SansBoldItalic.Dispose();
            MonoRegular.Dispose();
        }
    }

    sealed class PageCursor
    {
        readonly SKDocument _document;
        readonly PdfTheme _theme;
        SKCanvas? _canvas;
        float _y = Margin;

        public PageCursor(SKDocument document, PdfTheme theme)
        {
            _document = document;
            _theme = theme;
            NewPage();
        }

        public SKCanvas Canvas => _canvas!;
        public float Y { get => _y; set => _y = value; }

        public void EnsureSpace(float neededHeight)
        {
            if (_y + neededHeight > BottomLimit && _y > Margin + 1f)
            {
                NewPage();
            }
        }

        public void NewPage()
        {
            if (_canvas is not null)
            {
                _document.EndPage();
            }
            _canvas = _document.BeginPage(PageWidth, PageHeight);
            if (_theme.Background != SKColors.White)
            {
                _canvas.Clear(_theme.Background);
            }
            _y = Margin;
        }

        public void Finish()
        {
            if (_canvas is not null)
            {
                _document.EndPage();
                _canvas = null;
            }
        }
    }

    public static void Export(IReadOnlyList<MdBlock> blocks, string outputPath, ExportOptions options)
    {
        using var theme = new PdfTheme(options.DarkTheme);
        var metadata = new SKDocumentPdfMetadata
        {
            Title = string.IsNullOrWhiteSpace(options.Title) ? "MD Viewer" : options.Title,
            Creator = "MD Viewer",
        };

        using var stream = File.Create(outputPath);
        using var document = SKDocument.CreatePdf(stream, metadata)
            ?? throw new InvalidOperationException("No se pudo inicializar el generador de PDF.");

        var cursor = new PageCursor(document, theme);
        RenderBlocks(blocks, cursor, theme, indent: 0, baseColor: theme.Foreground);
        cursor.Finish();
        document.Close();
    }

    static void RenderBlocks(
        IReadOnlyList<MdBlock> blocks,
        PageCursor cursor,
        PdfTheme theme,
        float indent,
        SKColor baseColor)
    {
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            switch (block)
            {
                case MdHeading h:
                    RenderHeading(h, cursor, theme, indent);
                    break;
                case MdParagraph p:
                    RenderParagraph(p.Inlines, cursor, theme, indent, fontSize: 10.5f, lineHeight: 15.5f, baseColor, spaceAfter: 8f);
                    break;
                case MdList list:
                    RenderList(list, cursor, theme, indent, depth: 0, baseColor);
                    cursor.Y += 4f;
                    break;
                case MdQuote q:
                    RenderQuote(q, cursor, theme, indent);
                    break;
                case MdCodeBlock code:
                    RenderCodeBlock(code, cursor, theme, indent);
                    break;
                case MdTable table:
                    RenderTable(table, cursor, theme, indent);
                    break;
                case MdThematicBreak:
                    cursor.EnsureSpace(16f);
                    using (var rulePaint = new SKPaint { Color = theme.Border, StrokeWidth = 1f })
                    {
                        cursor.Canvas.DrawLine(Margin + indent, cursor.Y + 6f, PageWidth - Margin, cursor.Y + 6f, rulePaint);
                    }
                    cursor.Y += 16f;
                    break;
            }
        }
    }

    static void RenderHeading(MdHeading heading, PageCursor cursor, PdfTheme theme, float indent)
    {
        var size = heading.Level switch
        {
            1 => 20f,
            2 => 15.5f,
            3 => 13f,
            4 => 11.5f,
            _ => 10.5f,
        };
        var lineHeight = size * 1.32f;
        var spaceBefore = cursor.Y > Margin + 2f ? (heading.Level <= 2 ? 12f : 8f) : 0f;
        var color = heading.Level == 6 ? theme.Muted : theme.Foreground;
        var lines = LayoutInlines(heading.Inlines, ContentWidth - indent, size, lineHeight, color, theme, forceBold: true);

        // Evita títulos huérfanos al final de página
        var totalHeight = spaceBefore + lines.Sum(l => l.Height) + (heading.Level <= 2 ? 8f : 4f) + 20f;
        cursor.EnsureSpace(Math.Min(totalHeight, BottomLimit - Margin));
        if (cursor.Y > Margin + 2f) cursor.Y += spaceBefore;

        DrawWrappedLines(lines, cursor, Margin + indent, theme);

        if (heading.Level <= 2)
        {
            using var linePaint = new SKPaint { Color = theme.Border, StrokeWidth = 0.8f };
            cursor.Canvas.DrawLine(Margin + indent, cursor.Y + 2f, PageWidth - Margin, cursor.Y + 2f, linePaint);
            cursor.Y += 9f;
        }
        else
        {
            cursor.Y += 4f;
        }
    }

    static void RenderParagraph(
        IReadOnlyList<MdInline> inlines,
        PageCursor cursor,
        PdfTheme theme,
        float indent,
        float fontSize,
        float lineHeight,
        SKColor baseColor,
        float spaceAfter)
    {
        var lines = LayoutInlines(inlines, ContentWidth - indent, fontSize, lineHeight, baseColor, theme);
        DrawWrappedLines(lines, cursor, Margin + indent, theme);
        cursor.Y += spaceAfter;
    }

    static void RenderList(MdList list, PageCursor cursor, PdfTheme theme, float indent, int depth, SKColor baseColor)
    {
        var num = list.Start;
        var bulletIndent = indent + 14f;
        var textIndent = bulletIndent + 14f;
        var markerFont = theme.GetFont(10.5f);
        var markerPaint = theme.TextPaint;
        markerPaint.Color = baseColor;

        foreach (var item in list.Items)
        {
            var marker = list.IsOrdered ? $"{num}." : (depth % 2 == 0 ? "•" : "◦");
            num++;

            var primary = item.PrimaryInlines;
            if (primary.Count > 0)
            {
                var lines = LayoutInlines(primary, ContentWidth - textIndent, 10.5f, 15f, baseColor, theme);
                if (lines.Count > 0)
                {
                    cursor.EnsureSpace(lines[0].Height);
                    cursor.Canvas.DrawText(marker, Margin + bulletIndent, cursor.Y + lines[0].BaselineOffset, markerFont, markerPaint);
                    DrawWrappedLines(lines, cursor, Margin + textIndent, theme);
                    cursor.Y += 3f;
                }
            }

            foreach (var subBlock in item.Blocks)
            {
                if (subBlock is MdList nested)
                {
                    RenderList(nested, cursor, theme, indent + 14f, depth + 1, baseColor);
                }
                else if (subBlock is not MdParagraph)
                {
                    RenderBlocks([subBlock], cursor, theme, textIndent, baseColor);
                }
            }
        }
    }

    static void RenderQuote(MdQuote quote, PageCursor cursor, PdfTheme theme, float indent)
    {
        var quoteStartY = cursor.Y;
        var innerIndent = indent + 14f;
        cursor.EnsureSpace(20f);

        // Si el quote cabe en esta página dibujamos la barra continua; si cruza página, dibujamos por tramo
        var startPageY = cursor.Y;
        RenderBlocks(quote.Blocks, cursor, theme, innerIndent, theme.Muted);
        var endY = Math.Max(startPageY + 12f, cursor.Y - 4f);

        using var barPaint = new SKPaint { Color = theme.Border, StrokeWidth = 2.5f };
        var barX = Margin + indent + 4f;
        cursor.Canvas.DrawLine(barX, Math.Min(startPageY, endY - 10f), barX, endY, barPaint);
        if (endY > quoteStartY) cursor.Y += 4f;
    }

    static void RenderCodeBlock(MdCodeBlock code, PageCursor cursor, PdfTheme theme, float indent)
    {
        var fontSize = 8.8f;
        var lineHeight = 13f;
        var pad = 10f;
        var boxWidth = ContentWidth - indent;
        var font = theme.GetFont(fontSize, mono: true);
        var textPaint = theme.TextPaint;
        textPaint.Color = theme.Foreground;
        var bgPaint = theme.SubtleBgPaint;
        var borderPaint = theme.ThinBorderPaint;

        var rawLines = code.Code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var wrapped = new List<string>();
        foreach (var raw in rawLines)
        {
            wrapped.AddRange(WrapPlainString(raw, font, boxWidth - pad * 2));
        }
        if (wrapped.Count == 0) wrapped.Add(string.Empty);

        var idx = 0;
        while (idx < wrapped.Count)
        {
            var available = BottomLimit - cursor.Y - pad * 2;
            var linesFit = (int)Math.Floor(available / lineHeight);
            if (linesFit < 2)
            {
                cursor.NewPage();
                available = BottomLimit - cursor.Y - pad * 2;
                linesFit = Math.Max(1, (int)Math.Floor(available / lineHeight));
            }

            var take = Math.Min(wrapped.Count - idx, linesFit);
            var boxHeight = take * lineHeight + pad * 2;
            var rect = new SKRect(Margin + indent, cursor.Y, Margin + indent + boxWidth, cursor.Y + boxHeight);
            cursor.Canvas.DrawRoundRect(rect, 4f, 4f, bgPaint);
            cursor.Canvas.DrawRoundRect(rect, 4f, 4f, borderPaint);

            var baseline = cursor.Y + pad + fontSize * 0.95f;
            for (var k = 0; k < take; k++)
            {
                cursor.Canvas.DrawText(wrapped[idx + k], rect.Left + pad, baseline + k * lineHeight, font, textPaint);
            }

            cursor.Y += boxHeight;
            idx += take;
            if (idx < wrapped.Count) cursor.NewPage();
        }

        cursor.Y += 8f;
    }

    static void RenderTable(MdTable table, PageCursor cursor, PdfTheme theme, float indent)
    {
        if (table.Rows.Count == 0) return;
        var colCount = table.Rows.Max(r => r.Count);
        if (colCount == 0) return;

        var tableWidth = ContentWidth - indent;
        var colWidths = ComputeColumnWidths(table, colCount, tableWidth, theme);
        var cellPadX = 6f;
        var cellPadY = 5f;
        var lineHeight = 13.5f;

        List<WrappedLine>[] LayoutRow(IReadOnlyList<IReadOnlyList<MdInline>> row, bool isHeader)
        {
            var cellLines = new List<WrappedLine>[colCount];
            for (var c = 0; c < colCount; c++)
            {
                var inlines = c < row.Count ? row[c] : [];
                cellLines[c] = LayoutInlines(inlines, Math.Max(20f, colWidths[c] - cellPadX * 2), 9.5f, lineHeight, theme.Foreground, theme, forceBold: isHeader);
                if (cellLines[c].Count == 0)
                {
                    cellLines[c].Add(new WrappedLine([], lineHeight, 9.5f));
                }
            }
            return cellLines;
        }

        float MeasureRow(List<WrappedLine>[] cellLines) =>
            cellLines.Max(cl => cl.Sum(l => l.Height)) + cellPadY * 2;

        void DrawRow(List<WrappedLine>[] cellLines, float rowHeight, bool isHeader, bool isAlt)
        {
            var startY = cursor.Y;
            var x = Margin + indent;

            if (isHeader || isAlt)
            {
                cursor.Canvas.DrawRect(x, startY, tableWidth, rowHeight, theme.SubtleBgPaint);
            }

            var border = theme.ThinBorderPaint;
            cursor.Canvas.DrawRect(x, startY, tableWidth, rowHeight, border);

            for (var c = 0; c < colCount; c++)
            {
                if (c > 0) cursor.Canvas.DrawLine(x, startY, x, startY + rowHeight, border);

                var textY = startY + cellPadY;
                foreach (var line in cellLines[c])
                {
                    DrawRunsOnLine(line, cursor.Canvas, x + cellPadX, textY + line.BaselineOffset, theme);
                    textY += line.Height;
                }
                x += colWidths[c];
            }

            cursor.Y = startY + rowHeight;
        }

        var headerLines = table.HasHeader ? LayoutRow(table.Rows[0], isHeader: true) : null;
        var headerHeight = headerLines is not null ? MeasureRow(headerLines) : 0f;

        if (headerLines is not null)
        {
            cursor.EnsureSpace(headerHeight + 24f);
            DrawRow(headerLines, headerHeight, isHeader: true, isAlt: false);
        }

        var startRow = table.HasHeader ? 1 : 0;
        for (var r = startRow; r < table.Rows.Count; r++)
        {
            var cellLines = LayoutRow(table.Rows[r], isHeader: false);
            var rowHeight = MeasureRow(cellLines);
            if (cursor.Y + rowHeight > BottomLimit && cursor.Y > Margin + 1f)
            {
                cursor.NewPage();
                if (headerLines is not null)
                {
                    DrawRow(headerLines, headerHeight, isHeader: true, isAlt: false);
                }
            }
            DrawRow(cellLines, rowHeight, isHeader: false, isAlt: (r - startRow) % 2 == 1);
        }

        cursor.Y += 10f;
    }

    static float[] ComputeColumnWidths(MdTable table, int colCount, float totalWidth, PdfTheme theme)
    {
        var weights = new float[colCount];
        var font = theme.GetFont(9.5f);
        for (var c = 0; c < colCount; c++) weights[c] = 36f;

        foreach (var row in table.Rows)
        {
            for (var c = 0; c < Math.Min(colCount, row.Count); c++)
            {
                var w = font.MeasureText(MarkdownDocModel.ToPlainText(row[c])) + 16f;
                if (w > weights[c]) weights[c] = Math.Min(w, totalWidth * 0.65f);
            }
        }

        var sum = weights.Sum();
        if (sum <= 0) return Enumerable.Repeat(totalWidth / colCount, colCount).ToArray();
        return weights.Select(w => w / sum * totalWidth).ToArray();
    }

    static List<WrappedLine> LayoutInlines(
        IReadOnlyList<MdInline> inlines,
        float maxWidth,
        float fontSize,
        float lineHeight,
        SKColor baseColor,
        PdfTheme theme,
        bool forceBold = false)
    {
        var lines = new List<WrappedLine>();
        var currentRuns = new List<StyledRun>();
        var currentWidth = 0f;
        var baselineOffset = fontSize * 0.95f;

        var runText = new StringBuilder();
        SKFont? pendingFont = null;
        SKColor pendingColor = default;
        var pendingCode = false;
        var pendingStrike = false;

        void CommitPendingRun()
        {
            if (runText.Length == 0 || pendingFont is null) return;
            var text = runText.ToString();
            var width = pendingFont.MeasureText(text);
            currentRuns.Add(new StyledRun(text, pendingFont, pendingColor, pendingCode, pendingStrike, width));
            runText.Clear();
            pendingFont = null;
        }

        void FlushLine()
        {
            CommitPendingRun();
            lines.Add(new WrappedLine(currentRuns, lineHeight, baselineOffset));
            currentRuns = [];
            currentWidth = 0f;
        }

        foreach (var inline in inlines)
        {
            var font = theme.GetFont(
                inline.Code ? fontSize * 0.9f : fontSize,
                bold: forceBold || inline.Bold,
                italic: inline.Italic,
                mono: inline.Code);
            var color = !string.IsNullOrWhiteSpace(inline.LinkUrl) ? theme.Link : baseColor;

            foreach (var token in SplitIntoWrapTokens(inline.Text))
            {
                if (token == "\n")
                {
                    FlushLine();
                    continue;
                }

                var tokenWidth = font.MeasureText(token);
                if ((currentRuns.Count > 0 || runText.Length > 0)
                    && currentWidth + tokenWidth > maxWidth
                    && !string.IsNullOrWhiteSpace(token))
                {
                    FlushLine();
                }

                // Evita espacios iniciales al comienzo de una línea nueva
                if (currentRuns.Count == 0 && runText.Length == 0 && string.IsNullOrWhiteSpace(token)) continue;

                if (ReferenceEquals(pendingFont, font)
                    && pendingColor == color
                    && pendingCode == inline.Code
                    && pendingStrike == inline.Strike)
                {
                    runText.Append(token);
                }
                else
                {
                    CommitPendingRun();
                    pendingFont = font;
                    pendingColor = color;
                    pendingCode = inline.Code;
                    pendingStrike = inline.Strike;
                    runText.Append(token);
                }
                currentWidth += tokenWidth;
            }
        }

        CommitPendingRun();
        if (currentRuns.Count > 0 || lines.Count == 0)
        {
            lines.Add(new WrappedLine(currentRuns, lineHeight, baselineOffset));
        }
        return lines;
    }

    static IEnumerable<string> SplitIntoWrapTokens(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '\n')
            {
                yield return "\n";
                i++;
                continue;
            }
            if (text[i] == '\r')
            {
                i++;
                continue;
            }
            var isWs = char.IsWhiteSpace(text[i]);
            var start = i;
            i++;
            while (i < text.Length && text[i] is not '\n' and not '\r' && char.IsWhiteSpace(text[i]) == isWs)
            {
                i++;
            }
            yield return text[start..i];
        }
    }

    static IEnumerable<string> WrapPlainString(string text, SKFont font, float maxWidth)
    {
        if (text.Length == 0 || font.MeasureText(text) <= maxWidth)
        {
            yield return text;
            yield break;
        }

        var start = 0;
        while (start < text.Length)
        {
            var remaining = text.Length - start;
            if (font.MeasureText(text.AsSpan(start, remaining)) <= maxWidth)
            {
                yield return text[start..];
                yield break;
            }

            // Búsqueda binaria para hallar la longitud máxima que cabe sin O(L²) mediciones
            int lo = 1, hi = remaining;
            while (lo < hi)
            {
                var mid = lo + (hi - lo + 1) / 2;
                if (font.MeasureText(text.AsSpan(start, mid)) <= maxWidth)
                    lo = mid;
                else
                    hi = mid - 1;
            }

            yield return text.Substring(start, lo);
            start += lo;
        }
    }

    static void DrawWrappedLines(List<WrappedLine> lines, PageCursor cursor, float startX, PdfTheme theme)
    {
        foreach (var line in lines)
        {
            cursor.EnsureSpace(line.Height);
            DrawRunsOnLine(line, cursor.Canvas, startX, cursor.Y + line.BaselineOffset, theme);
            cursor.Y += line.Height;
        }
    }

    static void DrawRunsOnLine(WrappedLine line, SKCanvas canvas, float x, float baselineY, PdfTheme theme)
    {
        var textPaint = theme.TextPaint;
        var strikePaint = theme.StrikePaint;

        foreach (var run in line.Runs)
        {
            if (run.IsCode)
            {
                var bgRect = new SKRect(x - 1.5f, baselineY - run.Font.Size * 0.85f, x + run.Width + 1.5f, baselineY + run.Font.Size * 0.25f);
                canvas.DrawRoundRect(bgRect, 2.5f, 2.5f, theme.CodeBgPaint);
            }

            textPaint.Color = run.Color;
            canvas.DrawText(run.Text, x, baselineY, run.Font, textPaint);

            if (run.Strike)
            {
                strikePaint.Color = run.Color;
                var midY = baselineY - run.Font.Size * 0.3f;
                canvas.DrawLine(x, midY, x + run.Width, midY, strikePaint);
            }

            x += run.Width;
        }
    }
}
