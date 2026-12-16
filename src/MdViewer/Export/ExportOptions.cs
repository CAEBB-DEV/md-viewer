namespace MdViewer.Export;

public enum ExportFormatId
{
    Pdf,
    Docx,
    Odt,
    Rtf,
    Html,
    Pptx,
    Ppsx,
    Odp,
    Xlsx,
    Ods,
    Csv,
    Json,
    Xml,
}

public enum SlideSplitMode
{
    ByHeadings,
    BySeparator,
}

public sealed record ExportOptions
{
    public bool DarkTheme { get; init; } = false;
    public SlideSplitMode SlideSplitMode { get; init; } = SlideSplitMode.ByHeadings;
    public char CsvSeparator { get; init; } = ',';
    public string? Title { get; init; }
}

public sealed record ExportFormatInfo(
    ExportFormatId Id,
    string Extension,
    string Label,
    string Category,
    string Description,
    string FilePickerName);
