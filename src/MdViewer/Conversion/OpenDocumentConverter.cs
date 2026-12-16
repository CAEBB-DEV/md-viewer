using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MdViewer.Conversion;

/// <summary>
/// Convierte documentos OpenDocument (.odt, .ods, .odp) a Markdown compacto usando ZipArchive + System.Xml.Linq.
/// </summary>
public static class OpenDocumentConverter
{
    static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    static readonly XNamespace Presentation = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";
    static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";

    public static string ConvertOdt(string filePath, ConversionOptions options, List<string> warnings)
    {
        var doc = LoadContentXml(filePath, "documento OpenDocument (.odt)");
        var textBody = doc.Root?.Element(Office + "body")?.Element(Office + "text");
        if (textBody is null)
        {
            warnings.Add("El documento .odt no contiene texto.");
            return string.Empty;
        }

        var sb = new StringBuilder();
        AppendTextFlowBlocks(textBody, sb, options, isListContext: false);

        if (sb.Length == 0)
        {
            warnings.Add("El documento .odt no contiene texto extraíble.");
        }
        return sb.ToString();
    }

    public static string ConvertOds(string filePath, ConversionOptions options, List<string> warnings)
    {
        var doc = LoadContentXml(filePath, "hoja de cálculo OpenDocument (.ods)");
        var spreadsheet = doc.Root?.Element(Office + "body")?.Element(Office + "spreadsheet");
        if (spreadsheet is null)
        {
            warnings.Add("El archivo .ods no contiene hojas de cálculo.");
            return string.Empty;
        }

        var sb = new StringBuilder();
        var sheetIndex = 0;

        foreach (var table in spreadsheet.Elements(Table + "table"))
        {
            sheetIndex++;
            var sheetName = (string?)table.Attribute(Table + "name") ?? $"Hoja {sheetIndex}";
            var tableMd = ConvertTable(table, options.CompactTables, isSpreadsheet: true);

            if (tableMd.Length == 0)
            {
                if (!options.CompactWhitespace)
                {
                    if (sb.Length > 0) sb.Append("\n\n");
                    sb.Append("## ").Append(sheetName).Append("\n\n*(Hoja vacía)*");
                }
                continue;
            }

            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append("## ").Append(sheetName).Append("\n\n").Append(tableMd);
        }

        if (sb.Length == 0)
        {
            warnings.Add("El libro .ods no contiene datos.");
        }
        return sb.ToString();
    }

    public static string ConvertOdp(string filePath, ConversionOptions options, List<string> warnings)
    {
        var doc = LoadContentXml(filePath, "presentación OpenDocument (.odp)");
        var presentation = doc.Root?.Element(Office + "body")?.Element(Office + "presentation");
        if (presentation is null)
        {
            warnings.Add("La presentación .odp no contiene diapositivas.");
            return string.Empty;
        }

        var sb = new StringBuilder();
        var slideNum = 0;

        foreach (var page in presentation.Elements(Draw + "page"))
        {
            slideNum++;
            string? title = null;
            var bodyBlocks = new List<string>();

            CollectSlideElements(page, options, ref title, bodyBlocks);

            var notesText = options.IncludeSlideNotes ? ExtractNotes(page) : string.Empty;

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
            warnings.Add("La presentación .odp no contiene texto extraíble.");
        }
        return sb.ToString();
    }

    static XDocument LoadContentXml(string filePath, string label)
    {
        try
        {
            using var fs = File.OpenRead(filePath);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
            var entry = zip.GetEntry("content.xml")
                ?? throw new InvalidOperationException($"El archivo {label} no contiene content.xml.");
            using var xmlStream = entry.Open();
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit };
            using var reader = XmlReader.Create(xmlStream, settings);
            return XDocument.Load(reader);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException)
        {
            throw new InvalidOperationException($"No se pudo leer el {label}: {ex.Message}", ex);
        }
    }

    static void AppendTextFlowBlocks(XElement container, StringBuilder sb, ConversionOptions options, bool isListContext)
    {
        var previousWasList = isListContext;
        foreach (var child in container.Elements())
        {
            var name = child.Name;
            if (name == Text + "h")
            {
                var content = ExtractInlineText(child).Trim();
                if (content.Length == 0) continue;
                var level = Math.Clamp((int?)child.Attribute(Text + "outline-level") ?? 1, 1, 6);
                AppendBlock(sb, $"{new string('#', level)} {content}", isList: false, ref previousWasList);
            }
            else if (name == Text + "p")
            {
                var content = ExtractInlineText(child).Trim();
                if (content.Length == 0) continue;
                AppendBlock(sb, content, isList: false, ref previousWasList);
            }
            else if (name == Text + "list")
            {
                var listMd = ExtractList(child, depth: 0);
                if (listMd.Length > 0)
                {
                    AppendBlock(sb, listMd, isList: true, ref previousWasList);
                }
            }
            else if (name == Table + "table")
            {
                var tableMd = ConvertTable(child, options.CompactTables, isSpreadsheet: false);
                if (tableMd.Length > 0)
                {
                    AppendBlock(sb, tableMd, isList: false, ref previousWasList);
                }
            }
            else if (name == Text + "section")
            {
                AppendTextFlowBlocks(child, sb, options, previousWasList);
            }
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

    static string ExtractList(XElement listElement, int depth)
    {
        var lines = new List<string>();
        var indent = depth > 0 ? new string(' ', Math.Min(depth, 4) * 2) : string.Empty;

        foreach (var item in listElement.Elements(Text + "list-item"))
        {
            var itemParagraphs = new List<string>();
            foreach (var p in item.Elements().Where(e => e.Name == Text + "p" || e.Name == Text + "h"))
            {
                var txt = ExtractInlineText(p).Trim();
                if (txt.Length > 0) itemParagraphs.Add(txt);
            }

            if (itemParagraphs.Count > 0)
            {
                lines.Add($"{indent}- {string.Join(' ', itemParagraphs)}");
            }

            foreach (var subList in item.Elements(Text + "list"))
            {
                var nested = ExtractList(subList, depth + 1);
                if (nested.Length > 0) lines.Add(nested);
            }
        }

        return string.Join('\n', lines);
    }

    static string ExtractInlineText(XElement element)
    {
        var sb = new StringBuilder();
        AppendInlineChildren(element, sb);
        return MarkdownCleaner.StripInvisibleAndNormalizeSpaces(sb.ToString());
    }

    static void AppendInlineChildren(XElement element, StringBuilder sb)
    {
        foreach (var node in element.Nodes())
        {
            switch (node)
            {
                case XText text:
                    sb.Append(text.Value);
                    break;

                case XElement child:
                    if (child.Name == Text + "s")
                    {
                        var count = Math.Clamp((int?)child.Attribute(Text + "c") ?? 1, 1, 32);
                        sb.Append(' ', count);
                    }
                    else if (child.Name == Text + "tab" || child.Name == Text + "line-break")
                    {
                        sb.Append(' ');
                    }
                    else if (child.Name == Text + "a")
                    {
                        var linkText = ExtractInlineText(child).Trim();
                        var href = (string?)child.Attribute(XLink + "href");
                        if (linkText.Length == 0) continue;
                        if (!string.IsNullOrWhiteSpace(href) && !href.StartsWith('#'))
                        {
                            sb.Append(string.Equals(linkText, href, StringComparison.OrdinalIgnoreCase)
                                ? href
                                : $"[{linkText}]({href})");
                        }
                        else
                        {
                            sb.Append(linkText);
                        }
                    }
                    else if (child.Name == Text + "note")
                    {
                        // Omite notas al pie incrustadas que interrumpen la lectura lineal
                    }
                    else
                    {
                        AppendInlineChildren(child, sb);
                    }
                    break;
            }
        }
    }

    static IEnumerable<XElement> EnumerateTableRows(XElement container)
    {
        foreach (var child in container.Elements())
        {
            if (child.Name == Table + "table-row")
            {
                yield return child;
            }
            else if (child.Name == Table + "table-header-rows"
                     || child.Name == Table + "table-rows"
                     || child.Name == Table + "table-row-group")
            {
                foreach (var nestedRow in EnumerateTableRows(child))
                {
                    yield return nestedRow;
                }
            }
        }
    }

    static string ConvertTable(XElement tableElement, bool compact, bool isSpreadsheet)
    {
        var rows = new List<IReadOnlyList<string>>();

        foreach (var rowEl in EnumerateTableRows(tableElement))
        {

            var cells = new List<string>();
            var pendingEmptyCols = 0;
            var rowHasContent = false;

            foreach (var cellEl in rowEl.Elements().Where(e => e.Name == Table + "table-cell" || e.Name == Table + "covered-table-cell"))
            {
                var colsRepeated = Math.Max(1, (int?)cellEl.Attribute(Table + "number-columns-repeated") ?? 1);
                var cellText = ExtractCellText(cellEl);

                if (cellText.Length == 0)
                {
                    // No expandimos columnas vacías al final de la fila (LibreOffice escribe hasta 16384 columnas)
                    pendingEmptyCols = Math.Min(pendingEmptyCols + colsRepeated, 256);
                    continue;
                }

                for (var e = 0; e < pendingEmptyCols; e++) cells.Add(string.Empty);
                pendingEmptyCols = 0;

                var expandCols = Math.Min(colsRepeated, 64);
                for (var c = 0; c < expandCols; c++) cells.Add(cellText);
                rowHasContent = true;
            }

            if (!rowHasContent) continue;

            var rowsRepeated = isSpreadsheet
                ? Math.Clamp((int?)rowEl.Attribute(Table + "number-rows-repeated") ?? 1, 1, 1000)
                : 1;

            for (var r = 0; r < rowsRepeated; r++)
            {
                rows.Add(cells);
            }
        }

        return MarkdownCleaner.FormatTable(rows, compact);
    }

    static string ExtractCellText(XElement cellEl)
    {
        if (cellEl.Name == Table + "covered-table-cell") return string.Empty;

        var parts = new List<string>();
        foreach (var p in cellEl.Elements().Where(e => e.Name == Text + "p" || e.Name == Text + "h"))
        {
            var txt = ExtractInlineText(p).Trim();
            if (txt.Length > 0) parts.Add(txt);
        }
        return string.Join(' ', parts);
    }

    static void CollectSlideElements(
        XElement container,
        ConversionOptions options,
        ref string? title,
        List<string> bodyBlocks)
    {
        foreach (var child in container.Elements())
        {
            if (child.Name == Presentation + "notes") continue;

            if (child.Name == Draw + "g")
            {
                CollectSlideElements(child, options, ref title, bodyBlocks);
                continue;
            }

            if (child.Name == Draw + "frame")
            {
                var presClass = (string?)child.Attribute(Presentation + "class");
                if (presClass is "page-number" or "date-time" or "footer" or "header") continue;

                var table = child.Element(Table + "table");
                if (table is not null)
                {
                    var tableMd = ConvertTable(table, options.CompactTables, isSpreadsheet: false);
                    if (tableMd.Length > 0) bodyBlocks.Add(tableMd);
                    continue;
                }

                var textBox = child.Element(Draw + "text-box");
                if (textBox is null) continue;

                if (presClass == "title" && title is null)
                {
                    var parts = textBox.Elements()
                        .Where(e => e.Name == Text + "p" || e.Name == Text + "h")
                        .Select(e => ExtractInlineText(e).Trim())
                        .Where(t => t.Length > 0)
                        .ToList();
                    if (parts.Count > 0)
                    {
                        title = string.Join(' ', parts);
                        continue;
                    }
                }

                var sb = new StringBuilder();
                AppendTextFlowBlocks(textBox, sb, options, isListContext: false);
                if (sb.Length > 0) bodyBlocks.Add(sb.ToString());
            }
        }
    }

    static string ExtractNotes(XElement page)
    {
        var notes = page.Element(Presentation + "notes");
        if (notes is null) return string.Empty;

        var parts = new List<string>();
        foreach (var frame in notes.Descendants(Draw + "frame"))
        {
            var presClass = (string?)frame.Attribute(Presentation + "class");
            if (presClass is "page-number" or "page") continue;
            var textBox = frame.Element(Draw + "text-box");
            if (textBox is null) continue;

            foreach (var p in textBox.Elements().Where(e => e.Name == Text + "p" || e.Name == Text + "h"))
            {
                var txt = ExtractInlineText(p).Trim();
                if (txt.Length > 0) parts.Add(txt);
            }
        }

        return string.Join(' ', parts);
    }
}
