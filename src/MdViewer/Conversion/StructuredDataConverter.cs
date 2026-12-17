using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace MdViewer.Conversion;

/// <summary>
/// Convierte datos estructurados (.json y .xml) a Markdown compacto usando tablas para registros uniformes
/// y listas jerárquicas sin sintaxis redundante (llaves, comillas ni URIs de espacio de nombres).
/// </summary>
public static class StructuredDataConverter
{
    public static string ConvertJson(string filePath, ConversionOptions options, List<string> warnings)
    {
        JsonDocument doc;
        try
        {
            using var stream = File.OpenRead(filePath);
            doc = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
                MaxDepth = 64,
            });
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            throw new InvalidOperationException($"No se pudo leer el archivo JSON: {ex.Message}", ex);
        }

        using (doc)
        {
            var sb = new StringBuilder();
            RenderJsonElement(doc.RootElement, sb, depth: 0, options);

            var result = sb.ToString();
            if (string.IsNullOrWhiteSpace(result))
            {
                warnings.Add("El archivo JSON está vacío.");
                return string.Empty;
            }
            return result;
        }
    }

    public static string ConvertXml(string filePath, ConversionOptions options, List<string> warnings)
    {
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
            };
            using var stream = File.OpenRead(filePath);
            using var reader = XmlReader.Create(stream, settings);
            doc = XDocument.Load(reader);
        }
        catch (Exception ex) when (ex is XmlException or IOException)
        {
            throw new InvalidOperationException($"No se pudo leer el archivo XML: {ex.Message}", ex);
        }

        if (doc.Root is null)
        {
            warnings.Add("El archivo XML está vacío.");
            return string.Empty;
        }

        var sb = new StringBuilder();
        RenderXmlRoot(doc.Root, sb, options);

        var result = sb.ToString();
        if (string.IsNullOrWhiteSpace(result))
        {
            warnings.Add("El archivo XML no contiene datos.");
            return string.Empty;
        }
        return result;
    }

    static void RenderJsonElement(JsonElement el, StringBuilder sb, int depth, ConversionOptions options)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in el.EnumerateObject())
                {
                    if (IsCompactScalarOrInlineArray(prop.Value, out var inlineValue))
                    {
                        var indent = depth > 1 ? new string(' ', Math.Min(depth - 1, 4) * 2) : string.Empty;
                        sb.Append(indent).Append("- **").Append(prop.Name).Append("**: ").Append(inlineValue).Append('\n');
                        continue;
                    }

                    if (depth <= 2)
                    {
                        if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
                        if (sb.Length > 0) sb.Append('\n');
                        sb.Append('#', Math.Min(depth + 2, 6)).Append(' ').Append(prop.Name).Append("\n\n");
                        RenderJsonElement(prop.Value, sb, depth + 1, options);
                    }
                    else
                    {
                        var indent = new string(' ', Math.Min(depth - 1, 4) * 2);
                        sb.Append(indent).Append("- **").Append(prop.Name).Append("**\n");
                        RenderJsonElement(prop.Value, sb, depth + 1, options);
                    }
                }
                break;

            case JsonValueKind.Array:
                if (TryFormatJsonArrayAsTable(el, options.CompactTables, out var tableMd))
                {
                    if (sb.Length > 0 && !EndsWithDoubleNewline(sb))
                    {
                        sb.Append(sb[^1] == '\n' ? '\n' : "\n\n");
                    }
                    sb.Append(tableMd).Append("\n\n");
                    break;
                }

                var index = 0;
                foreach (var item in el.EnumerateArray())
                {
                    index++;
                    if (IsCompactScalarOrInlineArray(item, out var scalar))
                    {
                        var indent = depth > 0 ? new string(' ', Math.Min(depth, 4) * 2) : string.Empty;
                        sb.Append(indent).Append("- ").Append(scalar).Append('\n');
                    }
                    else
                    {
                        if (depth <= 1)
                        {
                            if (sb.Length > 0) sb.Append('\n');
                            sb.Append('#', Math.Min(depth + 2, 6)).Append(" Elemento ").Append(index).Append("\n\n");
                            RenderJsonElement(item, sb, depth + 1, options);
                        }
                        else
                        {
                            var indent = new string(' ', Math.Min(depth - 1, 4) * 2);
                            sb.Append(indent).Append("- **Elemento ").Append(index).Append("**\n");
                            RenderJsonElement(item, sb, depth + 1, options);
                        }
                    }
                }
                break;

            default:
                sb.Append(FormatJsonScalar(el));
                break;
        }
    }

    static bool TryFormatJsonArrayAsTable(JsonElement array, bool compact, out string tableMd)
    {
        tableMd = string.Empty;
        var count = array.GetArrayLength();
        if (count == 0) return false;

        var columns = new List<string>();
        var colSet = new HashSet<string>(StringComparer.Ordinal);

        foreach (var obj in array.EnumerateArray())
        {
            if (obj.ValueKind != JsonValueKind.Object) return false;
            foreach (var prop in obj.EnumerateObject())
            {
                if (!IsCompactScalarOrInlineArray(prop.Value, out _)) return false;
                if (colSet.Add(prop.Name))
                {
                    columns.Add(prop.Name);
                    if (columns.Count > 20) return false;
                }
            }
        }

        if (columns.Count == 0) return false;

        var rows = new List<IReadOnlyList<string>>(count + 1) { columns };
        foreach (var obj in array.EnumerateArray())
        {
            var row = new List<string>(columns.Count);
            foreach (var col in columns)
            {
                if (obj.TryGetProperty(col, out var val) && IsCompactScalarOrInlineArray(val, out var text))
                    row.Add(text);
                else
                    row.Add(string.Empty);
            }
            rows.Add(row);
        }

        tableMd = MarkdownCleaner.FormatTable(rows, compact);
        return tableMd.Length > 0;
    }

    static bool IsCompactScalarOrInlineArray(JsonElement el, out string formatted)
    {
        if (el.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null)
        {
            formatted = FormatJsonScalar(el);
            return true;
        }

        if (el.ValueKind == JsonValueKind.Array)
        {
            var parts = new List<string>();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                {
                    formatted = string.Empty;
                    return false;
                }
                var val = FormatJsonScalar(item);
                if (val.Length > 0) parts.Add(val);
                if (parts.Count > 12)
                {
                    formatted = string.Empty;
                    return false;
                }
            }
            formatted = string.Join(", ", parts);
            return true;
        }

        formatted = string.Empty;
        return false;
    }

    static string FormatJsonScalar(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? string.Empty,
        JsonValueKind.Number => el.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null => string.Empty,
        _ => el.GetRawText(),
    };

    static void RenderXmlRoot(XElement root, StringBuilder sb, ConversionOptions options)
    {
        var attrs = VisibleAttributes(root).ToList();
        var children = root.Elements().ToList();

        if (children.Count == 0 && attrs.Count == 0)
        {
            var text = root.Value.Trim();
            if (text.Length > 0) sb.Append("# ").Append(root.Name.LocalName).Append("\n\n").Append(text);
            return;
        }

        sb.Append("# ").Append(root.Name.LocalName).Append("\n\n");
        if (attrs.Count > 0)
        {
            foreach (var a in attrs)
            {
                sb.Append("- **@").Append(a.Name.LocalName).Append("**: ").Append(a.Value).Append('\n');
            }
            sb.Append('\n');
        }

        RenderXmlChildren(children, sb, depth: 0, options);
    }

    static void RenderXmlChildren(List<XElement> children, StringBuilder sb, int depth, ConversionOptions options)
    {
        // Agrupa elementos hermanos uniformes (p. ej. <item><nombre>..</nombre></item>) en una tabla GFM compacta
        var i = 0;
        while (i < children.Count)
        {
            var currentName = children[i].Name.LocalName;
            var j = i + 1;
            while (j < children.Count && children[j].Name.LocalName == currentName) j++;

            var groupCount = j - i;
            if (groupCount >= 2 && TryFormatXmlGroupAsTable(children.GetRange(i, groupCount), options.CompactTables, out var tableMd))
            {
                if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
                sb.Append(tableMd).Append("\n\n");
                i = j;
                continue;
            }

            for (var k = i; k < j; k++)
            {
                RenderXmlElement(children[k], sb, depth, options);
            }
            i = j;
        }
    }

    static void RenderXmlElement(XElement el, StringBuilder sb, int depth, ConversionOptions options)
    {
        var attrs = VisibleAttributes(el).ToList();
        var children = el.Elements().ToList();
        var indent = depth > 0 ? new string(' ', Math.Min(depth, 4) * 2) : string.Empty;
        var attrSuffix = attrs.Count > 0
            ? $" ({string.Join(", ", attrs.Select(a => $"{a.Name.LocalName}={a.Value}"))})"
            : string.Empty;

        if (children.Count == 0)
        {
            var val = el.Value.Trim();
            if (val.Length == 0 && attrSuffix.Length == 0) return;

            sb.Append(indent).Append("- **").Append(el.Name.LocalName).Append("**").Append(attrSuffix);
            if (val.Length > 0) sb.Append(": ").Append(val);
            sb.Append('\n');
            return;
        }

        if (depth == 0 && attrSuffix.Length == 0)
        {
            if (sb.Length > 0 && !EndsWithDoubleNewline(sb))
            {
                sb.Append(sb[^1] == '\n' ? '\n' : "\n\n");
            }
            sb.Append("## ").Append(el.Name.LocalName).Append("\n\n");
            RenderXmlChildren(children, sb, depth + 1, options);
            return;
        }

        sb.Append(indent).Append("- **").Append(el.Name.LocalName).Append("**").Append(attrSuffix).Append('\n');
        RenderXmlChildren(children, sb, depth + 1, options);
    }

    static bool EndsWithDoubleNewline(StringBuilder sb) =>
        sb.Length >= 2 && sb[^1] == '\n' && sb[^2] == '\n';

    static bool TryFormatXmlGroupAsTable(List<XElement> items, bool compact, out string tableMd)
    {
        tableMd = string.Empty;
        var columns = new List<string>();
        var colSet = new HashSet<string>(StringComparer.Ordinal);
        var extracted = new List<Dictionary<string, string>>(items.Count);

        foreach (var item in items)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var attr in VisibleAttributes(item))
            {
                var col = "@" + attr.Name.LocalName;
                map[col] = attr.Value;
                if (colSet.Add(col))
                {
                    columns.Add(col);
                    if (columns.Count > 20) return false;
                }
            }

            var subElements = item.Elements().ToList();
            if (subElements.Count == 0)
            {
                var text = item.Value.Trim();
                if (text.Length > 0)
                {
                    const string valueCol = "Valor";
                    map[valueCol] = text;
                    if (colSet.Add(valueCol)) columns.Add(valueCol);
                }
            }
            else
            {
                foreach (var sub in subElements)
                {
                    if (sub.HasElements || VisibleAttributes(sub).Any()) return false;
                    var col = sub.Name.LocalName;
                    var val = sub.Value.Trim();
                    map[col] = map.TryGetValue(col, out var prev) ? $"{prev}, {val}" : val;
                    if (colSet.Add(col))
                    {
                        columns.Add(col);
                        if (columns.Count > 20) return false;
                    }
                }
            }

            extracted.Add(map);
        }

        if (columns.Count == 0) return false;

        var rows = new List<IReadOnlyList<string>>(items.Count + 1) { columns };
        foreach (var map in extracted)
        {
            rows.Add(columns.Select(c => map.GetValueOrDefault(c, string.Empty)).ToList());
        }

        tableMd = MarkdownCleaner.FormatTable(rows, compact);
        return tableMd.Length > 0;
    }

    static IEnumerable<XAttribute> VisibleAttributes(XElement el) =>
        el.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace != XNamespace.Xmlns);
}
