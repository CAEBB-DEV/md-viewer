using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using OxSheetData = DocumentFormat.OpenXml.Spreadsheet.SheetData;

namespace MdViewer.Export;

/// <summary>
/// Exporta tablas o secciones de Markdown a Excel (.xlsx) o CSV (.csv con BOM UTF-8).
/// </summary>
internal static class SpreadsheetExporter
{
    public static void ExportXlsx(IReadOnlyList<MdBlock> blocks, string outputPath)
    {
        var sheets = MarkdownDocModel.ExtractTablesOrSections(blocks);

        using var doc = SpreadsheetDocument.Create(outputPath, SpreadsheetDocumentType.Workbook);
        var wbPart = doc.AddWorkbookPart();
        wbPart.Workbook = new Workbook();

        var stylesPart = wbPart.AddNewPart<WorkbookStylesPart>();
        stylesPart.Stylesheet = BuildStylesheet();

        var sheetsEl = wbPart.Workbook.AppendChild(new Sheets());
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        uint sheetId = 1;

        foreach (var sheet in sheets)
        {
            var wsPart = wbPart.AddNewPart<WorksheetPart>();
            var sheetData = new OxSheetData();

            var maxCols = 0;
            foreach (var r in sheet.Rows)
            {
                if (r.Count > maxCols) maxCols = r.Count;
            }
            var colNames = new string[maxCols];
            for (var c = 0; c < maxCols; c++) colNames[c] = ColumnName(c);

            for (var r = 0; r < sheet.Rows.Count; r++)
            {
                var isHeader = sheet.HasHeader && r == 0;
                var rowNumber = (r + 1).ToString(CultureInfo.InvariantCulture);
                var row = new Row { RowIndex = (uint)(r + 1) };
                for (var c = 0; c < sheet.Rows[r].Count; c++)
                {
                    row.Append(BuildCell(colNames[c] + rowNumber, sheet.Rows[r][c], isHeader));
                }
                sheetData.Append(row);
            }

            wsPart.Worksheet = new Worksheet(sheetData);
            var safeName = SanitizeSheetName(sheet.Name, usedNames);
            sheetsEl.Append(new Sheet
            {
                Id = wbPart.GetIdOfPart(wsPart),
                SheetId = sheetId++,
                Name = safeName,
            });
        }
    }

    public static void ExportCsv(IReadOnlyList<MdBlock> blocks, string outputPath, ExportOptions options)
    {
        var sheets = MarkdownDocModel.ExtractTablesOrSections(blocks);
        var sep = options.CsvSeparator;
        using var writer = new StreamWriter(outputPath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        for (var s = 0; s < sheets.Count; s++)
        {
            if (s > 0) writer.WriteLine();
            if (sheets.Count > 1)
            {
                WriteCsvField(writer, sheets[s].Name, sep);
                writer.WriteLine();
            }
            foreach (var row in sheets[s].Rows)
            {
                for (var c = 0; c < row.Count; c++)
                {
                    if (c > 0) writer.Write(sep);
                    WriteCsvField(writer, row[c], sep);
                }
                writer.WriteLine();
            }
        }
    }

    static Cell BuildCell(string reference, string rawValue, bool isHeader)
    {
        var styleIndex = isHeader ? 1U : 0U;
        if (!isHeader && double.TryParse(rawValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
            double.IsFinite(num))
        {
            return new Cell
            {
                CellReference = reference,
                DataType = CellValues.Number,
                CellValue = new CellValue(num.ToString("G15", CultureInfo.InvariantCulture)),
                StyleIndex = styleIndex,
            };
        }

        return new Cell
        {
            CellReference = reference,
            DataType = CellValues.InlineString,
            InlineString = new InlineString(new Text(rawValue) { Space = SpaceProcessingModeValues.Preserve }),
            StyleIndex = styleIndex,
        };
    }

    static Stylesheet BuildStylesheet() =>
        new(
            new Fonts(
                new Font(new FontSize { Val = 11 }, new FontName { Val = "Calibri" }),
                new Font(new Bold(), new FontSize { Val = 11 }, new FontName { Val = "Calibri" })),
            new Fills(
                new Fill(new PatternFill { PatternType = PatternValues.None }),
                new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
                new Fill(new PatternFill(new ForegroundColor { Rgb = "FFF6F8FA" }) { PatternType = PatternValues.Solid })),
            new Borders(new Border()),
            new CellFormats(
                new CellFormat { FontId = 0, FillId = 0, BorderId = 0 },
                new CellFormat { FontId = 1, FillId = 2, BorderId = 0, ApplyFont = true, ApplyFill = true }));

    static string SanitizeSheetName(string name, HashSet<string> usedNames)
    {
        var hasInvalid = false;
        foreach (var ch in name)
        {
            if (ch is '\\' or '/' or '?' or '*' or '[' or ']' or ':')
            {
                hasInvalid = true;
                break;
            }
        }

        var clean = hasInvalid
            ? string.Create(name.Length, name, static (span, src) =>
            {
                for (var i = 0; i < src.Length; i++)
                {
                    var ch = src[i];
                    span[i] = ch is '\\' or '/' or '?' or '*' or '[' or ']' or ':' ? '_' : ch;
                }
            })
            : name;

        clean = clean.Trim('\'', ' ');
        if (clean.Length == 0) clean = "Hoja";
        if (clean.Length > 31) clean = clean[..31];

        var candidate = clean;
        var n = 2;
        while (!usedNames.Add(candidate))
        {
            var suffix = $" ({n++})";
            var maxBase = Math.Max(1, 31 - suffix.Length);
            candidate = (clean.Length > maxBase ? clean[..maxBase] : clean) + suffix;
        }
        return candidate;
    }

    static string ColumnName(int zeroBasedIndex)
    {
        Span<char> chars = stackalloc char[8];
        var pos = chars.Length;
        var n = zeroBasedIndex + 1;
        while (n > 0)
        {
            n--;
            chars[--pos] = (char)('A' + (n % 26));
            n /= 26;
        }
        return new string(chars[pos..]);
    }

    static void WriteCsvField(StreamWriter writer, string value, char separator)
    {
        if (value.Contains(separator) || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            writer.Write('"');
            writer.Write(value.Replace("\"", "\"\"", StringComparison.Ordinal));
            writer.Write('"');
            return;
        }
        writer.Write(value);
    }
}
