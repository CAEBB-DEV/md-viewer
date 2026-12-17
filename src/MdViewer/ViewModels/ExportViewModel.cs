using System;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using MdViewer.Export;

namespace MdViewer.ViewModels;

public partial class ExportViewModel : ObservableObject
{
    static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(SelectedFormatInfo),
        nameof(FormatDescription),
        nameof(ExtensionSuffix),
        nameof(ShowThemeOption),
        nameof(ShowSlideSplitOption),
        nameof(ShowCsvOption),
        nameof(IsPdf),
        nameof(IsDocx),
        nameof(IsOdt),
        nameof(IsRtf),
        nameof(IsHtml),
        nameof(IsPptx),
        nameof(IsPpsx),
        nameof(IsOdp),
        nameof(IsXlsx),
        nameof(IsOds),
        nameof(IsCsv),
        nameof(IsJson),
        nameof(IsXml))]
    public partial ExportFormatId SelectedFormat { get; set; } = ExportFormatId.Pdf;

    public bool IsPdf { get => SelectedFormat == ExportFormatId.Pdf; set { if (value) SelectedFormat = ExportFormatId.Pdf; } }
    public bool IsDocx { get => SelectedFormat == ExportFormatId.Docx; set { if (value) SelectedFormat = ExportFormatId.Docx; } }
    public bool IsOdt { get => SelectedFormat == ExportFormatId.Odt; set { if (value) SelectedFormat = ExportFormatId.Odt; } }
    public bool IsRtf { get => SelectedFormat == ExportFormatId.Rtf; set { if (value) SelectedFormat = ExportFormatId.Rtf; } }
    public bool IsHtml { get => SelectedFormat == ExportFormatId.Html; set { if (value) SelectedFormat = ExportFormatId.Html; } }
    public bool IsPptx { get => SelectedFormat == ExportFormatId.Pptx; set { if (value) SelectedFormat = ExportFormatId.Pptx; } }
    public bool IsPpsx { get => SelectedFormat == ExportFormatId.Ppsx; set { if (value) SelectedFormat = ExportFormatId.Ppsx; } }
    public bool IsOdp { get => SelectedFormat == ExportFormatId.Odp; set { if (value) SelectedFormat = ExportFormatId.Odp; } }
    public bool IsXlsx { get => SelectedFormat == ExportFormatId.Xlsx; set { if (value) SelectedFormat = ExportFormatId.Xlsx; } }
    public bool IsOds { get => SelectedFormat == ExportFormatId.Ods; set { if (value) SelectedFormat = ExportFormatId.Ods; } }
    public bool IsCsv { get => SelectedFormat == ExportFormatId.Csv; set { if (value) SelectedFormat = ExportFormatId.Csv; } }
    public bool IsJson { get => SelectedFormat == ExportFormatId.Json; set { if (value) SelectedFormat = ExportFormatId.Json; } }
    public bool IsXml { get => SelectedFormat == ExportFormatId.Xml; set { if (value) SelectedFormat = ExportFormatId.Xml; } }

    public ExportFormatInfo SelectedFormatInfo => DocumentExporterService.GetFormatInfo(SelectedFormat);
    public string FormatDescription => SelectedFormatInfo.Description;
    public string ExtensionSuffix => "." + SelectedFormatInfo.Extension;

    public bool ShowThemeOption => SelectedFormat is ExportFormatId.Pdf or ExportFormatId.Html;
    public bool ShowSlideSplitOption => SelectedFormat is ExportFormatId.Pptx or ExportFormatId.Ppsx or ExportFormatId.Odp;
    public bool ShowCsvOption => SelectedFormat == ExportFormatId.Csv;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLightTheme), nameof(IsDarkTheme))]
    public partial bool DarkTheme { get; set; }

    public bool IsLightTheme { get => !DarkTheme; set { if (value) DarkTheme = false; } }
    public bool IsDarkTheme { get => DarkTheme; set { if (value) DarkTheme = true; } }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SplitByHeadings), nameof(SplitBySeparator))]
    public partial SlideSplitMode SlideSplitMode { get; set; } = SlideSplitMode.ByHeadings;

    public bool SplitByHeadings { get => SlideSplitMode == SlideSplitMode.ByHeadings; set { if (value) SlideSplitMode = SlideSplitMode.ByHeadings; } }
    public bool SplitBySeparator { get => SlideSplitMode == SlideSplitMode.BySeparator; set { if (value) SlideSplitMode = SlideSplitMode.BySeparator; } }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CsvComma), nameof(CsvSemicolon))]
    public partial char CsvSeparator { get; set; } = ',';

    public bool CsvComma { get => CsvSeparator == ','; set { if (value) CsvSeparator = ','; } }
    public bool CsvSemicolon { get => CsvSeparator == ';'; set { if (value) CsvSeparator = ';'; } }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    public partial string OutputDirectory { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    public partial string OutputFileName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool OpenAfterExport { get; set; } = true;

    [ObservableProperty]
    public partial double ProgressValue { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    public partial bool IsExporting { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    [ObservableProperty]
    public partial bool IsError { get; set; }

    [ObservableProperty]
    public partial string? LastExportedPath { get; set; }

    public bool CanExport =>
        !IsExporting
        && !string.IsNullOrWhiteSpace(OutputDirectory)
        && !string.IsNullOrWhiteSpace(OutputFileName);

    public void PrepareForDocument(string? documentFolder, string? fileName)
    {
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        OutputFileName = string.IsNullOrWhiteSpace(baseName) ? "Documento" : baseName;

        var defaultDir = !string.IsNullOrWhiteSpace(documentFolder)
            ? documentFolder
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(defaultDir))
            defaultDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        OutputDirectory = defaultDir;
        ClearStatus();
    }

    public void ClearStatus()
    {
        StatusMessage = null;
        IsError = false;
        LastExportedPath = null;
        ProgressValue = 0;
    }

    public bool TryBuildOutputPath(out string outputPath, out string? error)
    {
        outputPath = string.Empty;
        error = null;

        var dir = OutputDirectory.Trim();
        if (string.IsNullOrEmpty(dir))
        {
            error = "Indica una carpeta de destino.";
            return false;
        }

        var rawName = OutputFileName.Trim();
        if (rawName.EndsWith(ExtensionSuffix, StringComparison.OrdinalIgnoreCase))
        {
            rawName = rawName[..^ExtensionSuffix.Length].TrimEnd();
        }

        if (string.IsNullOrEmpty(rawName) || rawName is "." or "..")
        {
            error = "Indica un nombre de archivo válido.";
            return false;
        }

        if (rawName.IndexOfAny(InvalidFileNameChars) >= 0 || rawName.Contains('/') || rawName.Contains('\\'))
        {
            error = "El nombre del archivo contiene caracteres no permitidos.";
            return false;
        }

        outputPath = Path.Combine(dir, rawName + ExtensionSuffix);
        return true;
    }

    public Task<bool> ExportAsync(string markdown, string? title)
    {
        if (!TryBuildOutputPath(out var outputPath, out var validationError))
        {
            IsError = true;
            StatusMessage = validationError;
            ProgressValue = 0;
            return Task.FromResult(false);
        }

        return ExportToPathAsync(markdown, outputPath, title);
    }

    public async Task<bool> ExportToPathAsync(string markdown, string outputPath, string? title)
    {
        if (IsExporting) return false;

        IsExporting = true;
        IsError = false;
        LastExportedPath = null;
        ProgressValue = 10;
        StatusMessage = $"Exportando a {SelectedFormatInfo.Label}…";

        try
        {
            var options = new ExportOptions
            {
                DarkTheme = DarkTheme,
                SlideSplitMode = SlideSplitMode,
                CsvSeparator = CsvSeparator,
                Title = title,
            };

            var progress = new Progress<int>(p => ProgressValue = p);
            await DocumentExporterService.ExportAsync(markdown, outputPath, SelectedFormat, options, progress: progress);
            ProgressValue = 100;
            LastExportedPath = Path.GetFullPath(outputPath);
            StatusMessage = $"Exportado: {Path.GetFileName(outputPath)}";
            return true;
        }
        catch (Exception ex)
        {
            ProgressValue = 0;
            IsError = true;
            StatusMessage = $"Error al exportar: {ex.Message}";
            return false;
        }
        finally
        {
            IsExporting = false;
        }
    }
}
