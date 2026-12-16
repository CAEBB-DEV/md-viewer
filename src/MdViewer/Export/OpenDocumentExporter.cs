using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace MdViewer.Export;

/// <summary>
/// Exporta el modelo Markdown a paquetes OpenDocument estándar (.odt, .ods, .odp) en .NET puro.
/// </summary>
internal static class OpenDocumentExporter
{
    static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    static readonly XNamespace Style = "urn:oasis:names:tc:opendocument:xmlns:style:1.0";
    static readonly XNamespace Text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
    static readonly XNamespace Table = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    static readonly XNamespace Draw = "urn:oasis:names:tc:opendocument:xmlns:drawing:1.0";
    static readonly XNamespace Presentation = "urn:oasis:names:tc:opendocument:xmlns:presentation:1.0";
    static readonly XNamespace Fo = "urn:oasis:names:tc:opendocument:xmlns:xsl-fo-compatible:1.0";
    static readonly XNamespace Svg = "urn:oasis:names:tc:opendocument:xmlns:svg-compatible:1.0";
    static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";
    static readonly XNamespace Manifest = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";

    public static void ExportOdt(IReadOnlyList<MdBlock> blocks, string outputPath)
    {
        var body = new XElement(Office + "text");
        AppendFlowBlocks(blocks, body);

        WritePackage(outputPath, "application/vnd.oasis.opendocument.text", BuildContentDocument(body));
    }

    public static void ExportOds(IReadOnlyList<MdBlock> blocks, string outputPath)
    {
        var sheets = MarkdownDocModel.ExtractTablesOrSections(blocks);
        var spreadsheet = new XElement(Office + "spreadsheet");

        foreach (var sheet in sheets)
        {
            var tableEl = new XElement(Table + "table", new XAttribute(Table + "name", sheet.Name));
            for (var r = 0; r < sheet.Rows.Count; r++)
            {
                var tr = new XElement(Table + "table-row");
                var isHeader = sheet.HasHeader && r == 0;
                foreach (var val in sheet.Rows[r])
                {
                    if (!isHeader && double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
                        double.IsFinite(num))
                    {
                        tr.Add(new XElement(Table + "table-cell",
                            new XAttribute(Office + "value-type", "float"),
                            new XAttribute(Office + "value", num.ToString("G15", CultureInfo.InvariantCulture)),
                            new XElement(Text + "p", val)));
                    }
                    else
                    {
                        tr.Add(new XElement(Table + "table-cell",
                            new XAttribute(Office + "value-type", "string"),
                            new XElement(Text + "p", val)));
                    }
                }
                tableEl.Add(tr);
            }
            spreadsheet.Add(tableEl);
        }

        WritePackage(outputPath, "application/vnd.oasis.opendocument.spreadsheet", BuildContentDocument(spreadsheet));
    }

    public static void ExportOdp(IReadOnlyList<MdBlock> blocks, string outputPath, ExportOptions options)
    {
        var slides = MarkdownDocModel.BuildSlides(blocks, options.SlideSplitMode);
        if (slides.Count == 0)
        {
            slides = [new SlideContent(options.Title ?? "Documento", [], null)];
        }

        var presEl = new XElement(Office + "presentation");
        var slideNum = 0;

        foreach (var slide in slides)
        {
            slideNum++;
            var page = new XElement(Draw + "page", new XAttribute(Draw + "name", $"page{slideNum}"));
            var yCm = 1.4;

            if (!string.IsNullOrWhiteSpace(slide.Title))
            {
                page.Add(new XElement(Draw + "frame",
                    new XAttribute(Presentation + "class", "title"),
                    new XAttribute(Svg + "x", "1.8cm"),
                    new XAttribute(Svg + "y", "1.0cm"),
                    new XAttribute(Svg + "width", "24.4cm"),
                    new XAttribute(Svg + "height", "2.4cm"),
                    new XElement(Draw + "text-box", new XElement(Text + "p", slide.Title))));
                yCm = 4.0;
            }

            var tables = slide.BodyBlocks.OfType<MdTable>().ToList();
            var bodyBlocks = slide.BodyBlocks.Where(b => b is not MdTable).ToList();

            if (bodyBlocks.Count > 0)
            {
                var textBox = new XElement(Draw + "text-box");
                AppendFlowBlocks(bodyBlocks, textBox);
                var heightCm = tables.Count > 0 ? 7.0 : (18.0 - yCm);
                page.Add(new XElement(Draw + "frame",
                    new XAttribute(Presentation + "class", "outline"),
                    new XAttribute(Svg + "x", "1.8cm"),
                    new XAttribute(Svg + "y", $"{yCm.ToString("0.0", CultureInfo.InvariantCulture)}cm"),
                    new XAttribute(Svg + "width", "24.4cm"),
                    new XAttribute(Svg + "height", $"{heightCm.ToString("0.0", CultureInfo.InvariantCulture)}cm"),
                    textBox));
                yCm += heightCm + 0.6;
            }

            foreach (var table in tables)
            {
                page.Add(new XElement(Draw + "frame",
                    new XAttribute(Svg + "x", "1.8cm"),
                    new XAttribute(Svg + "y", $"{Math.Min(yCm, 14.0).ToString("0.0", CultureInfo.InvariantCulture)}cm"),
                    new XAttribute(Svg + "width", "24.4cm"),
                    new XAttribute(Svg + "height", "5.5cm"),
                    BuildOdfTable(table)));
                yCm += 6.0;
            }

            if (!string.IsNullOrWhiteSpace(slide.Notes))
            {
                page.Add(new XElement(Presentation + "notes",
                    new XElement(Draw + "frame",
                        new XAttribute(Presentation + "class", "notes"),
                        new XElement(Draw + "text-box", new XElement(Text + "p", slide.Notes)))));
            }

            presEl.Add(page);
        }

        WritePackage(outputPath, "application/vnd.oasis.opendocument.presentation", BuildContentDocument(presEl));
    }

    static XDocument BuildContentDocument(XElement bodyChild)
    {
        var autoStyles = new XElement(Office + "automatic-styles",
            new XElement(Style + "style",
                new XAttribute(Style + "name", "BoldSpan"),
                new XAttribute(Style + "family", "text"),
                new XElement(Style + "text-properties", new XAttribute(Fo + "font-weight", "bold"))),
            new XElement(Style + "style",
                new XAttribute(Style + "name", "ItalicSpan"),
                new XAttribute(Style + "family", "text"),
                new XElement(Style + "text-properties", new XAttribute(Fo + "font-style", "italic"))),
            new XElement(Style + "style",
                new XAttribute(Style + "name", "CodeSpan"),
                new XAttribute(Style + "family", "text"),
                new XElement(Style + "text-properties", new XAttribute(Style + "font-name", "Consolas"))),
            new XElement(Style + "style",
                new XAttribute(Style + "name", "CodePara"),
                new XAttribute(Style + "family", "paragraph"),
                new XElement(Style + "text-properties", new XAttribute(Style + "font-name", "Consolas"))));

        var root = new XElement(Office + "document-content",
            new XAttribute(XNamespace.Xmlns + "office", Office),
            new XAttribute(XNamespace.Xmlns + "style", Style),
            new XAttribute(XNamespace.Xmlns + "text", Text),
            new XAttribute(XNamespace.Xmlns + "table", Table),
            new XAttribute(XNamespace.Xmlns + "draw", Draw),
            new XAttribute(XNamespace.Xmlns + "presentation", Presentation),
            new XAttribute(XNamespace.Xmlns + "fo", Fo),
            new XAttribute(XNamespace.Xmlns + "svg", Svg),
            new XAttribute(XNamespace.Xmlns + "xlink", XLink),
            new XAttribute(Office + "version", "1.3"),
            autoStyles,
            new XElement(Office + "body", bodyChild));

        return new XDocument(new XDeclaration("1.0", "UTF-8", null), root);
    }

    static void AppendFlowBlocks(IReadOnlyList<MdBlock> blocks, XElement container)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MdHeading h:
                    var hEl = new XElement(Text + "h", new XAttribute(Text + "outline-level", h.Level));
                    AppendInlines(h.Inlines, hEl);
                    container.Add(hEl);
                    break;

                case MdParagraph p:
                    var pEl = new XElement(Text + "p");
                    AppendInlines(p.Inlines, pEl);
                    container.Add(pEl);
                    break;

                case MdList list:
                    container.Add(BuildList(list));
                    break;

                case MdQuote q:
                    var qt = MarkdownDocModel.ExtractQuotePlainText(q);
                    if (qt.Length > 0) container.Add(new XElement(Text + "p", qt));
                    break;

                case MdCodeBlock code:
                    foreach (var line in code.Code.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
                    {
                        container.Add(new XElement(Text + "p", new XAttribute(Text + "style-name", "CodePara"), line));
                    }
                    break;

                case MdTable table:
                    container.Add(BuildOdfTable(table));
                    break;

                case MdThematicBreak:
                    container.Add(new XElement(Text + "p", "---"));
                    break;
            }
        }
    }

    static XElement BuildList(MdList list)
    {
        var listEl = new XElement(Text + "list");
        foreach (var item in list.Items)
        {
            var liEl = new XElement(Text + "list-item");
            if (item.PrimaryInlines.Count > 0)
            {
                var pEl = new XElement(Text + "p");
                AppendInlines(item.PrimaryInlines, pEl);
                liEl.Add(pEl);
            }
            foreach (var nested in item.NestedLists)
            {
                liEl.Add(BuildList(nested));
            }
            listEl.Add(liEl);
        }
        return listEl;
    }

    static void AppendInlines(IReadOnlyList<MdInline> inlines, XElement parent)
    {
        foreach (var inline in inlines)
        {
            XNode content = new XText(inline.Text);
            if (inline.Code)
            {
                content = new XElement(Text + "span", new XAttribute(Text + "style-name", "CodeSpan"), content);
            }
            else if (inline.Bold)
            {
                content = new XElement(Text + "span", new XAttribute(Text + "style-name", "BoldSpan"), content);
            }
            else if (inline.Italic)
            {
                content = new XElement(Text + "span", new XAttribute(Text + "style-name", "ItalicSpan"), content);
            }

            if (!string.IsNullOrWhiteSpace(inline.LinkUrl))
            {
                content = new XElement(Text + "a",
                    new XAttribute(XLink + "type", "simple"),
                    new XAttribute(XLink + "href", inline.LinkUrl),
                    content);
            }

            parent.Add(content);
        }
    }

    static XElement BuildOdfTable(MdTable model)
    {
        var colCount = Math.Max(1, model.Rows.Max(r => r.Count));
        var tableEl = new XElement(Table + "table");
        tableEl.Add(new XElement(Table + "table-column", new XAttribute(Table + "number-columns-repeated", colCount)));

        foreach (var row in model.Rows)
        {
            var tr = new XElement(Table + "table-row");
            for (var c = 0; c < colCount; c++)
            {
                var cellInlines = c < row.Count ? row[c] : [];
                var p = new XElement(Text + "p");
                AppendInlines(cellInlines, p);
                tr.Add(new XElement(Table + "table-cell", new XAttribute(Office + "value-type", "string"), p));
            }
            tableEl.Add(tr);
        }

        return tableEl;
    }

    static void WritePackage(string outputPath, string mimeType, XDocument contentDoc)
    {
        using var fs = File.Create(outputPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        // Especificación ODF: "mimetype" debe ser la primera entrada sin compresión
        var mimeEntry = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
        using (var ms = new StreamWriter(mimeEntry.Open(), new UTF8Encoding(false)))
        {
            ms.Write(mimeType);
        }

        var manifestDoc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement(Manifest + "manifest",
                new XAttribute(XNamespace.Xmlns + "manifest", Manifest),
                new XAttribute(Manifest + "version", "1.3"),
                new XElement(Manifest + "file-entry",
                    new XAttribute(Manifest + "full-path", "/"),
                    new XAttribute(Manifest + "media-type", mimeType)),
                new XElement(Manifest + "file-entry",
                    new XAttribute(Manifest + "full-path", "content.xml"),
                    new XAttribute(Manifest + "media-type", "text/xml")),
                new XElement(Manifest + "file-entry",
                    new XAttribute(Manifest + "full-path", "styles.xml"),
                    new XAttribute(Manifest + "media-type", "text/xml"))));

        var stylesDoc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement(Office + "document-styles",
                new XAttribute(XNamespace.Xmlns + "office", Office),
                new XAttribute(Office + "version", "1.3")));

        WriteXmlEntry(zip, "META-INF/manifest.xml", manifestDoc);
        WriteXmlEntry(zip, "styles.xml", stylesDoc);
        WriteXmlEntry(zip, "content.xml", contentDoc);
    }

    static void WriteXmlEntry(ZipArchive zip, string entryName, XDocument doc)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        doc.Save(stream);
    }
}
