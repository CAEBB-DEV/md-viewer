using System;
using System.Collections.Generic;
using System.IO;
using DocSharp.Binary.DocFileFormat;
using DocSharp.Binary.OpenXmlLib;
using DocSharp.Binary.StructuredStorage.Reader;
using BinaryWordDoc = DocSharp.Binary.OpenXmlLib.WordprocessingML.WordprocessingDocument;

namespace MdViewer.Conversion;

/// <summary>
/// Convierte documentos Word binarios (.doc) a Markdown mediante DocSharp.Binary -> DOCX en memoria,
/// detectando también archivos RTF o DOCX renombrados como .doc.
/// </summary>
public static class DocConverter
{
    public static string Convert(string filePath, ConversionOptions options, List<string> warnings)
    {
        var header = ReadMagicHeader(filePath, 8);
        if (IsZipHeader(header))
        {
            return DocxConverter.Convert(filePath, options, warnings);
        }

        if (IsRtfHeader(header))
        {
            return RtfConverter.Convert(filePath, options, warnings);
        }

        if (!IsOle2Header(header))
        {
            throw new InvalidOperationException("El archivo .doc no tiene una cabecera válida de Word 97-2003, RTF o DOCX.");
        }

        try
        {
            using var ms = new MemoryStream();
            using (var reader = new StructuredStorageReader(filePath))
            {
                var wordDoc = new WordDocument(reader);
                using var outDoc = BinaryWordDoc.Create(ms, WordprocessingDocumentType.Document);
                DocSharp.Binary.WordprocessingMLMapping.Converter.Convert(wordDoc, outDoc);
            }

            using var docxStream = ms.TryGetBuffer(out var seg)
                ? new MemoryStream(seg.Array!, seg.Offset, seg.Count, writable: false)
                : new MemoryStream(ms.ToArray(), writable: false);
            return DocxConverter.Convert(docxStream, options, warnings);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"No se pudo convertir el archivo .doc: {ex.Message}", ex);
        }
    }

    internal static byte[] ReadMagicHeader(string filePath, int count)
    {
        using var fs = File.OpenRead(filePath);
        var buf = new byte[Math.Min(count, fs.Length)];
        var read = fs.Read(buf, 0, buf.Length);
        return read == buf.Length ? buf : buf[..read];
    }

    internal static bool IsZipHeader(byte[] header) =>
        header.Length >= 4 && header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04;

    internal static bool IsOle2Header(byte[] header) =>
        header.Length >= 8 &&
        header[0] == 0xD0 && header[1] == 0xCF && header[2] == 0x11 && header[3] == 0xE0 &&
        header[4] == 0xA1 && header[5] == 0xB1 && header[6] == 0x1A && header[7] == 0xE1;

    static bool IsRtfHeader(byte[] header) =>
        header.Length >= 5 &&
        header[0] == '{' && header[1] == '\\' && header[2] == 'r' && header[3] == 't' && header[4] == 'f';
}
