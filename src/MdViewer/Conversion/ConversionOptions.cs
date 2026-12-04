namespace MdViewer.Conversion;

/// <summary>
/// Opciones de conversión a Markdown orientadas a minimizar el consumo de tokens para modelos de IA.
/// </summary>
public sealed record ConversionOptions
{
    /// <summary>Tablas GFM sin relleno de espacios, omitiendo filas y columnas vacías.</summary>
    public bool CompactTables { get; init; } = true;

    /// <summary>Elimina encabezados/pies repetidos, números de página y une líneas partidas en PDFs.</summary>
    public bool StripPdfNoise { get; init; } = true;

    /// <summary>Omite imágenes incrustadas o etiquetas de imagen redundantes para ahorrar tokens.</summary>
    public bool OmitImages { get; init; } = true;

    /// <summary>Incluye las notas del presentador en presentaciones PPT/PPTX.</summary>
    public bool IncludeSlideNotes { get; init; } = true;

    /// <summary>Compacta saltos de línea, espacios redundantes, caracteres invisibles y omite hojas/diapositivas vacías.</summary>
    public bool CompactWhitespace { get; init; } = true;

    /// <summary>Agrega un encabezado `# nombre_archivo` si el documento no comienza con título.</summary>
    public bool IncludeSourceHeader { get; init; } = false;
}
