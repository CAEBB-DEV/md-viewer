using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using ExcelDataReader;

namespace MdViewer.Conversion;

/// <summary>
/// Convierte libros de cálculo (.xls, .xlsx, .xlsm) y archivos CSV (.csv) en tablas Markdown compactas sin filas/columnas vacías.
/// </summary>
public static class SpreadsheetConverter
{
    public static string Convert(string filePath, ConversionOptions options, List<string> warnings)
    {
        using var stream = File.OpenRead(filePath);
        return Convert(stream, options, warnings);
    }

    public static string Convert(Stream stream, ConversionOptions options, List<string> warnings)
    {
        IExcelDataReader reader;
        try
        {
            reader = ExcelReaderFactory.CreateReader(stream);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"No se pudo leer la hoja de cálculo: {ex.Message}", ex);
        }

        using (reader)
        {
            var sb = new StringBuilder();
            var sheetIndex = 0;

            do
            {
                sheetIndex++;
                var sheetName = string.IsNullOrWhiteSpace(reader.Name) ? $"Hoja {sheetIndex}" : reader.Name.Trim();
                var tableMd = MarkdownCleaner.FormatTable(ReadSheetRows(reader), options.CompactTables);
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
            while (reader.NextResult());

            if (sb.Length == 0)
            {
                warnings.Add("El libro de cálculo no contiene datos.");
            }

            return sb.ToString();
        }
    }

    public static string ConvertCsv(string filePath, ConversionOptions options, List<string> warnings)
    {
        using var stream = File.OpenRead(filePath);
        return ConvertCsv(stream, options, warnings);
    }

    public static string ConvertCsv(Stream stream, ConversionOptions options, List<string> warnings)
    {
        IExcelDataReader reader;
        try
        {
            reader = ExcelReaderFactory.CreateCsvReader(stream, new ExcelReaderConfiguration
            {
                AutodetectSeparators = [',', ';', '\t', '|'],
                FallbackEncoding = Encoding.GetEncoding(1252),
            });
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"No se pudo leer el archivo CSV: {ex.Message}", ex);
        }

        using (reader)
        {
            var tableMd = MarkdownCleaner.FormatTable(ReadSheetRows(reader), options.CompactTables);
            if (tableMd.Length == 0)
            {
                warnings.Add("El archivo CSV no contiene datos.");
            }
            return tableMd;
        }
    }

    static List<IReadOnlyList<string>> ReadSheetRows(IExcelDataReader reader)
    {
        var rawRows = new List<IReadOnlyList<string>>();
        while (reader.Read())
        {
            var fieldCount = reader.FieldCount;
            var row = new List<string>(fieldCount);
            for (var c = 0; c < fieldCount; c++)
            {
                row.Add(FormatCellValue(reader.GetValue(c)));
            }
            rawRows.Add(row);
        }
        return rawRows;
    }

    static string FormatCellValue(object? value) => value switch
    {
        null => string.Empty,
        DBNull => string.Empty,
        bool b => b ? "true" : "false",
        DateTime dt => dt.TimeOfDay == TimeSpan.Zero
            ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        float f => f.ToString("G9", CultureInfo.InvariantCulture),
        double d => d.ToString("G15", CultureInfo.InvariantCulture),
        decimal m => m.ToString("G29", CultureInfo.InvariantCulture),
        IFormattable fmt => fmt.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}
