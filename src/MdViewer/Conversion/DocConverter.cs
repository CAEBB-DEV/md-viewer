using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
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
            return ExtractRtfText(filePath);
        }

        if (!IsOle2Header(header))
        {
            throw new InvalidOperationException("El archivo .doc no tiene una cabecera válida de Word 97-2003, RTF o DOCX.");
        }

        try
        {
            byte[] docxBytes;
            using (var reader = new StructuredStorageReader(filePath))
            {
                var wordDoc = new WordDocument(reader);
                using var ms = new MemoryStream();
                using (var outDoc = BinaryWordDoc.Create(ms, WordprocessingDocumentType.Document))
                {
                    DocSharp.Binary.WordprocessingMLMapping.Converter.Convert(wordDoc, outDoc);
                }
                docxBytes = ms.ToArray();
            }

            using var docxStream = new MemoryStream(docxBytes, writable: false);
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

    static string ExtractRtfText(string filePath)
    {
        var rtf = File.ReadAllText(filePath, Encoding.Latin1);
        var cp1252 = Encoding.GetEncoding(1252);
        var sb = new StringBuilder();
        var skipStack = new Stack<bool>();
        var skipCurrent = false;
        var i = 0;

        while (i < rtf.Length)
        {
            var c = rtf[i];
            if (c == '{')
            {
                skipStack.Push(skipCurrent);
                i++;
                continue;
            }
            if (c == '}')
            {
                skipCurrent = skipStack.Count > 0 && skipStack.Pop();
                i++;
                continue;
            }

            if (c == '\\')
            {
                i++;
                if (i >= rtf.Length) break;

                var next = rtf[i];
                if (next is '\\' or '{' or '}')
                {
                    if (!skipCurrent) sb.Append(next);
                    i++;
                    continue;
                }
                if (next == '\'')
                {
                    if (i + 2 < rtf.Length &&
                        byte.TryParse(rtf.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
                    {
                        if (!skipCurrent) sb.Append(cp1252.GetString([b]));
                        i += 3;
                    }
                    else i++;
                    continue;
                }
                if (next == '~')
                {
                    if (!skipCurrent) sb.Append(' ');
                    i++;
                    continue;
                }
                if (next == '*')
                {
                    skipCurrent = true;
                    i++;
                    continue;
                }

                var wordStart = i;
                while (i < rtf.Length && char.IsLetter(rtf[i])) i++;
                var word = rtf[wordStart..i];

                var numStart = i;
                if (i < rtf.Length && (rtf[i] == '-' || char.IsDigit(rtf[i])))
                {
                    i++;
                    while (i < rtf.Length && char.IsDigit(rtf[i])) i++;
                }
                var numStr = rtf[numStart..i];
                if (i < rtf.Length && rtf[i] == ' ') i++;

                if (word is "fonttbl" or "colortbl" or "stylesheet" or "info" or "pict" or "object" or "header" or "footer")
                {
                    skipCurrent = true;
                }
                else if (!skipCurrent)
                {
                    switch (word)
                    {
                        case "par":
                        case "line":
                            sb.Append("\n\n");
                            break;
                        case "tab":
                            sb.Append(' ');
                            break;
                        case "u" when int.TryParse(numStr, out var codePoint):
                            if (codePoint < 0) codePoint += 65536;
                            sb.Append((char)codePoint);
                            if (i < rtf.Length && rtf[i] == '?') i++;
                            break;
                    }
                }
                continue;
            }

            if (c is not '\r' and not '\n' && !skipCurrent)
            {
                sb.Append(c);
            }
            i++;
        }

        return sb.ToString();
    }
}
