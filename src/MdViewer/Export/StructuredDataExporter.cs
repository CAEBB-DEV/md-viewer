using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Xml.Linq;

namespace MdViewer.Export;

/// <summary>
/// Exporta el modelo Markdown a JSON o XML estructurado.
/// </summary>
internal static class StructuredDataExporter
{
    static readonly JsonWriterOptions JsonOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static void ExportJson(IReadOnlyList<MdBlock> blocks, string outputPath, ExportOptions options)
    {
        using var fs = File.Create(outputPath);
        using var writer = new Utf8JsonWriter(fs, JsonOptions);
        writer.WriteStartObject();
        if (!string.IsNullOrWhiteSpace(options.Title))
        {
            writer.WriteString("title", options.Title);
        }
        writer.WritePropertyName("blocks");
        WriteJsonBlocks(writer, blocks);
        writer.WriteEndObject();
    }

    public static void ExportXml(IReadOnlyList<MdBlock> blocks, string outputPath, ExportOptions options)
    {
        var root = new XElement("document");
        if (!string.IsNullOrWhiteSpace(options.Title))
        {
            root.Add(new XAttribute("title", options.Title));
        }

        foreach (var block in blocks)
        {
            root.Add(BuildXmlBlock(block));
        }

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        using var fs = File.Create(outputPath);
        using var sw = new StreamWriter(fs, new UTF8Encoding(false));
        doc.Save(sw);
    }

    static void WriteJsonBlocks(Utf8JsonWriter writer, IReadOnlyList<MdBlock> blocks)
    {
        writer.WriteStartArray();
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MdHeading h:
                    writer.WriteStartObject();
                    writer.WriteString("type", "heading");
                    writer.WriteNumber("level", h.Level);
                    writer.WriteString("text", MarkdownDocModel.ToPlainText(h.Inlines));
                    writer.WriteEndObject();
                    break;

                case MdParagraph p:
                    writer.WriteStartObject();
                    writer.WriteString("type", "paragraph");
                    writer.WriteString("text", MarkdownDocModel.ToPlainText(p.Inlines));
                    writer.WriteEndObject();
                    break;

                case MdList list:
                    writer.WriteStartObject();
                    writer.WriteString("type", list.IsOrdered ? "ordered_list" : "list");
                    writer.WritePropertyName("items");
                    WriteJsonListItems(writer, list);
                    writer.WriteEndObject();
                    break;

                case MdQuote q:
                    writer.WriteStartObject();
                    writer.WriteString("type", "quote");
                    writer.WriteString("text", MarkdownDocModel.ExtractQuotePlainText(q));
                    writer.WriteEndObject();
                    break;

                case MdCodeBlock code:
                    writer.WriteStartObject();
                    writer.WriteString("type", "code");
                    if (!string.IsNullOrWhiteSpace(code.Language)) writer.WriteString("language", code.Language);
                    writer.WriteString("content", code.Code);
                    writer.WriteEndObject();
                    break;

                case MdTable table:
                    writer.WriteStartObject();
                    writer.WriteString("type", "table");
                    writer.WritePropertyName("rows");
                    WriteJsonTableRows(writer, table);
                    writer.WriteEndObject();
                    break;

                case MdThematicBreak:
                    writer.WriteStartObject();
                    writer.WriteString("type", "separator");
                    writer.WriteEndObject();
                    break;
            }
        }
        writer.WriteEndArray();
    }

    static void WriteJsonListItems(Utf8JsonWriter writer, MdList list)
    {
        writer.WriteStartArray();
        foreach (var item in list.Items)
        {
            var text = MarkdownDocModel.ToPlainText(item.PrimaryInlines);
            var nested = item.NestedLists.ToList();
            if (nested.Count == 0)
            {
                writer.WriteStringValue(text);
            }
            else
            {
                writer.WriteStartObject();
                writer.WriteString("text", text);
                writer.WritePropertyName("children");
                writer.WriteStartArray();
                foreach (var n in nested) WriteJsonListItems(writer, n);
                writer.WriteEndArray();
                writer.WriteEndObject();
            }
        }
        writer.WriteEndArray();
    }

    static void WriteJsonTableRows(Utf8JsonWriter writer, MdTable table)
    {
        writer.WriteStartArray();
        if (table.HasHeader && table.Rows.Count >= 1)
        {
            var headers = table.Rows[0].Select((c, idx) =>
            {
                var h = MarkdownDocModel.ToPlainText(c).Trim();
                return h.Length > 0 ? h : $"col{idx + 1}";
            }).ToList();

            for (var r = 1; r < table.Rows.Count; r++)
            {
                writer.WriteStartObject();
                for (var c = 0; c < headers.Count; c++)
                {
                    var val = c < table.Rows[r].Count ? MarkdownDocModel.ToPlainText(table.Rows[r][c]) : string.Empty;
                    writer.WriteString(headers[c], val);
                }
                writer.WriteEndObject();
            }
        }
        else
        {
            foreach (var row in table.Rows)
            {
                writer.WriteStartArray();
                foreach (var cell in row) writer.WriteStringValue(MarkdownDocModel.ToPlainText(cell));
                writer.WriteEndArray();
            }
        }
        writer.WriteEndArray();
    }

    static XElement BuildXmlBlock(MdBlock block) => block switch
    {
        MdHeading h => new XElement("heading",
            new XAttribute("level", h.Level),
            MarkdownDocModel.ToPlainText(h.Inlines)),

        MdParagraph p => new XElement("paragraph", MarkdownDocModel.ToPlainText(p.Inlines)),

        MdList list => new XElement("list",
            new XAttribute("ordered", list.IsOrdered),
            list.Items.Select(item =>
            {
                var el = new XElement("item", MarkdownDocModel.ToPlainText(item.PrimaryInlines));
                foreach (var nested in item.NestedLists) el.Add(BuildXmlBlock(nested));
                return el;
            })),

        MdQuote q => new XElement("quote", MarkdownDocModel.ExtractQuotePlainText(q)),

        MdCodeBlock code => new XElement("code",
            string.IsNullOrWhiteSpace(code.Language) ? null : new XAttribute("language", code.Language),
            code.Code),

        MdTable table => BuildXmlTable(table),

        MdThematicBreak => new XElement("separator"),

        _ => new XElement("block"),
    };

    static XElement BuildXmlTable(MdTable table)
    {
        var tableEl = new XElement("table");
        if (table.HasHeader && table.Rows.Count >= 1)
        {
            var headers = table.Rows[0].Select((c, idx) =>
            {
                var h = MarkdownDocModel.ToPlainText(c).Trim();
                return h.Length > 0 ? h : $"col{idx + 1}";
            }).ToList();

            for (var r = 1; r < table.Rows.Count; r++)
            {
                var rowEl = new XElement("row");
                for (var c = 0; c < headers.Count; c++)
                {
                    var val = c < table.Rows[r].Count ? MarkdownDocModel.ToPlainText(table.Rows[r][c]) : string.Empty;
                    rowEl.Add(new XElement("cell", new XAttribute("column", headers[c]), val));
                }
                tableEl.Add(rowEl);
            }
        }
        else
        {
            foreach (var row in table.Rows)
            {
                tableEl.Add(new XElement("row", row.Select(c => new XElement("cell", MarkdownDocModel.ToPlainText(c)))));
            }
        }
        return tableEl;
    }
}
