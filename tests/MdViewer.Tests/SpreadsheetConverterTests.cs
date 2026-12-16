using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using MdViewer.Conversion;
using Xunit;

namespace MdViewer.Tests;

public sealed class SpreadsheetConverterTests
{
    [Fact]
    public void SpreadsheetConverter_ConvertsXlsxWithMultipleSheetsAndDropsEmptyRowsCols()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("datos.xlsx");
        CreateSampleXlsx(path);

        var warnings = new List<string>();
        var md = MarkdownCleaner.Clean(SpreadsheetConverter.Convert(path, new ConversionOptions(), warnings), new ConversionOptions());

        Assert.Empty(warnings);
        Assert.Contains("## Ventas", md);
        Assert.Contains("|Producto|Precio|\n|---|---|\n|Teclado|25.5|", md);
        Assert.DoesNotContain("## Vacía", md);
    }

    [Fact]
    public void SpreadsheetConverter_ConvertsRealBinaryBiffXls()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("legacy.xls");
        WriteMinimalBiff2Xls(path);

        var warnings = new List<string>();
        var md = MarkdownCleaner.Clean(SpreadsheetConverter.Convert(path, new ConversionOptions(), warnings), new ConversionOptions());

        Assert.Empty(warnings);
        Assert.Contains("|Item|Total|\n|---|---|\n|Plan|42|", md);
    }

    [Fact]
    public async System.Threading.Tasks.Task SpreadsheetConverter_ConvertsXlsmAndCsvWithSemicolonAndQuotes()
    {
        using var tmp = new TempDir();
        var xlsmPath = tmp.FilePath("macros.xlsm");
        CreateSampleXlsx(xlsmPath);
        var xlsmResult = await DocumentConverterService.ConvertAsync(xlsmPath);
        Assert.Contains("|Producto|Precio|\n|---|---|\n|Teclado|25.5|", xlsmResult.Markdown);

        var csvPath = tmp.FilePath("datos.csv");
        File.WriteAllText(csvPath, "Nombre;Descripción;Monto\n\"Ana, López\";Servicio;120.50\n", Encoding.UTF8);
        var csvResult = await DocumentConverterService.ConvertAsync(csvPath);
        Assert.Empty(csvResult.Warnings);
        Assert.Equal("|Nombre|Descripción|Monto|\n|---|---|---|\n|Ana, López|Servicio|120.50|", csvResult.Markdown);
    }

    static void CreateSampleXlsx(string path)
    {
        using var doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var wbPart = doc.AddWorkbookPart();
        wbPart.Workbook = new Workbook();
        var sheets = wbPart.Workbook.AppendChild(new Sheets());

        var ws1Part = wbPart.AddNewPart<WorksheetPart>();
        ws1Part.Worksheet = new Worksheet(new SheetData(
            new Row(
                MakeTextCell("A1", "Producto"),
                MakeTextCell("B1", ""),
                MakeTextCell("C1", "Precio")),
            new Row(
                MakeTextCell("A2", "Teclado"),
                MakeTextCell("B2", ""),
                MakeNumericCell("C2", "25.5"))
        ));
        sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(ws1Part), SheetId = 1, Name = "Ventas" });

        var ws2Part = wbPart.AddNewPart<WorksheetPart>();
        ws2Part.Worksheet = new Worksheet(new SheetData());
        sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(ws2Part), SheetId = 2, Name = "Vacía" });
    }

    static Cell MakeTextCell(string reference, string value) =>
        new() { CellReference = reference, DataType = CellValues.InlineString, InlineString = new InlineString(new Text(value)) };

    static Cell MakeNumericCell(string reference, string value) =>
        new() { CellReference = reference, DataType = CellValues.Number, CellValue = new CellValue(value) };

    // Genera un archivo BIFF2 (.xls binario real) válido para ExcelDataReader
    static void WriteMinimalBiff2Xls(string path)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

        void Record(ushort opcode, byte[] payload)
        {
            bw.Write(opcode);
            bw.Write((ushort)payload.Length);
            bw.Write(payload);
        }

        byte[] Label(ushort row, ushort col, string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text);
            var buf = new byte[8 + bytes.Length];
            BitConverter.GetBytes(row).CopyTo(buf, 0);
            BitConverter.GetBytes(col).CopyTo(buf, 2);
            buf[7] = (byte)bytes.Length;
            bytes.CopyTo(buf, 8);
            return buf;
        }

        byte[] IntegerCell(ushort row, ushort col, ushort value)
        {
            var buf = new byte[9];
            BitConverter.GetBytes(row).CopyTo(buf, 0);
            BitConverter.GetBytes(col).CopyTo(buf, 2);
            BitConverter.GetBytes(value).CopyTo(buf, 7);
            return buf;
        }

        // BOF BIFF2 (opcode 0x0009): version 2 (0x0002), worksheet (0x0010)
        Record(0x0009, [0x02, 0x00, 0x10, 0x00]);
        Record(0x0004, Label(0, 0, "Item"));
        Record(0x0004, Label(0, 1, "Total"));
        Record(0x0004, Label(1, 0, "Plan"));
        Record(0x0002, IntegerCell(1, 1, 42));
        // EOF (opcode 0x000A)
        Record(0x000A, []);
        bw.Flush();

        File.WriteAllBytes(path, ms.ToArray());
    }
}
