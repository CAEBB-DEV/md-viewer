using System;
using System.Collections.Generic;
using System.IO;
using DocSharp.Binary.OpenXmlLib;
using DocSharp.Binary.PptFileFormat;
using DocSharp.Binary.StructuredStorage.Reader;
using BinaryPptDoc = DocSharp.Binary.OpenXmlLib.PresentationML.PresentationDocument;

namespace MdViewer.Conversion;

/// <summary>
/// Convierte presentaciones PowerPoint binarias (.ppt y .pps) a Markdown mediante DocSharp.Binary -> PPTX en memoria.
/// </summary>
public static class PptConverter
{
    public static string Convert(string filePath, ConversionOptions options, List<string> warnings)
    {
        var header = DocConverter.ReadMagicHeader(filePath, 8);
        if (DocConverter.IsZipHeader(header))
        {
            return PptxConverter.Convert(filePath, options, warnings);
        }

        if (!DocConverter.IsOle2Header(header))
        {
            throw new InvalidOperationException("El archivo PowerPoint no tiene una cabecera válida de PowerPoint 97-2003.");
        }

        try
        {
            using var ms = new MemoryStream();
            using (var reader = new StructuredStorageReader(filePath))
            {
                var pptDoc = new PowerpointDocument(reader);
                var docType = Path.GetExtension(filePath).Equals(".pps", StringComparison.OrdinalIgnoreCase)
                    ? PresentationDocumentType.Slideshow
                    : DocSharp.Binary.PresentationMLMapping.Converter.DetectOutputType(pptDoc);
                using var outDoc = BinaryPptDoc.Create(ms, docType);
                DocSharp.Binary.PresentationMLMapping.Converter.Convert(pptDoc, outDoc);
            }

            using var pptxStream = ms.TryGetBuffer(out var seg)
                ? new MemoryStream(seg.Array!, seg.Offset, seg.Count, writable: false)
                : new MemoryStream(ms.ToArray(), writable: false);
            return PptxConverter.Convert(pptxStream, options, warnings);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"No se pudo convertir el archivo PowerPoint: {ex.Message}", ex);
        }
    }
}
