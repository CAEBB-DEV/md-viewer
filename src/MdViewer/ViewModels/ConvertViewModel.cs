using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdViewer.Conversion;

namespace MdViewer.ViewModels;

public enum ConvertOutputMode
{
    NextToOriginal,
    CustomFolder,
    OpenInViewerOnly,
}

public enum ConvertFileStatus
{
    Pending,
    Converting,
    Done,
    Error,
}

public partial class ConvertFileItem : ObservableObject
{
    public string SourcePath { get; }
    public string FileName { get; }
    public string FormatBadge { get; }
    public long SourceBytes { get; }
    public string SourceSizeText { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(CanOpen), nameof(CanCopy), nameof(IsError), nameof(IsDone))]
    public partial ConvertFileStatus Status { get; set; } = ConvertFileStatus.Pending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    public partial string? WarningText { get; set; }

    [ObservableProperty]
    public partial string? OutputPath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCopy), nameof(CanOpen))]
    public partial string? Markdown { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial int EstimatedTokens { get; set; }

    public bool IsError => Status == ConvertFileStatus.Error;
    public bool IsDone => Status == ConvertFileStatus.Done;
    public bool HasWarning => !string.IsNullOrEmpty(WarningText);
    public bool CanCopy => Status == ConvertFileStatus.Done && !string.IsNullOrEmpty(Markdown);
    public bool CanOpen => Status == ConvertFileStatus.Done && (OutputPath is not null || Markdown is not null);

    public string StatusText => Status switch
    {
        ConvertFileStatus.Pending => "Pendiente",
        ConvertFileStatus.Converting => "Convirtiendo…",
        ConvertFileStatus.Done => OutputPath is not null
            ? $"{TokenEstimator.FormatTokens(EstimatedTokens)} · Guardado"
            : TokenEstimator.FormatTokens(EstimatedTokens),
        ConvertFileStatus.Error => string.IsNullOrWhiteSpace(ErrorMessage) ? "Error" : $"Error: {ErrorMessage}",
        _ => string.Empty,
    };

    public ConvertFileItem(string sourcePath)
    {
        SourcePath = Path.GetFullPath(sourcePath);
        FileName = Path.GetFileName(SourcePath);
        FormatBadge = Path.GetExtension(SourcePath).TrimStart('.').ToUpperInvariant();
        SourceBytes = File.Exists(SourcePath) ? new FileInfo(SourcePath).Length : 0;
        SourceSizeText = TokenEstimator.FormatBytes(SourceBytes);
    }
}

public partial class ConvertViewModel : ObservableObject
{
    static readonly StringComparison PathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    CancellationTokenSource? _cts;

    public ObservableCollection<ConvertFileItem> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomFolderMode))]
    public partial ConvertOutputMode OutputMode { get; set; } = ConvertOutputMode.NextToOriginal;

    public bool SaveNextToOriginal
    {
        get => OutputMode == ConvertOutputMode.NextToOriginal;
        set { if (value) SetOutputMode(ConvertOutputMode.NextToOriginal); }
    }

    public bool SaveToCustomFolder
    {
        get => OutputMode == ConvertOutputMode.CustomFolder;
        set { if (value) SetOutputMode(ConvertOutputMode.CustomFolder); }
    }

    public bool OpenInViewerOnly
    {
        get => OutputMode == ConvertOutputMode.OpenInViewerOnly;
        set { if (value) SetOutputMode(ConvertOutputMode.OpenInViewerOnly); }
    }

    public bool IsCustomFolderMode => OutputMode == ConvertOutputMode.CustomFolder;

    void SetOutputMode(ConvertOutputMode mode)
    {
        OutputMode = mode;
        OnPropertyChanged(nameof(SaveNextToOriginal));
        OnPropertyChanged(nameof(SaveToCustomFolder));
        OnPropertyChanged(nameof(OpenInViewerOnly));
        OnPropertyChanged(nameof(CanConvert));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConvert))]
    public partial string? CustomOutputFolder { get; set; }

    [ObservableProperty]
    public partial bool CompactForAi { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeSlideNotes { get; set; } = true;

    [ObservableProperty]
    public partial bool OverwriteExisting { get; set; } = false;

    [ObservableProperty]
    public partial bool OpenWhenDone { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConvert))]
    public partial bool IsConverting { get; set; }

    [ObservableProperty]
    public partial int ProgressValue { get; set; }

    [ObservableProperty]
    public partial int ProgressMax { get; set; } = 1;

    [ObservableProperty]
    public partial string SummaryText { get; set; } = "Agrega o arrastra archivos PDF, Word, PowerPoint o Excel.";

    [ObservableProperty]
    public partial bool CopiedAllNotice { get; set; }

    public bool HasItems => Items.Count > 0;
    public bool HasConvertedItems => Items.Any(i => i.CanCopy);

    public bool CanConvert =>
        !IsConverting &&
        Items.Count > 0 &&
        (!IsCustomFolderMode || !string.IsNullOrWhiteSpace(CustomOutputFolder));

    public Action<string>? OpenSavedFile { get; set; }
    public Action<string, string>? OpenGeneratedMarkdown { get; set; }

    public ConvertViewModel()
    {
        Items.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasItems));
            OnPropertyChanged(nameof(HasConvertedItems));
            OnPropertyChanged(nameof(CanConvert));
            UpdateSummary();
        };
    }

    /// <summary>Agrega archivos o carpetas (buscando recursivamente formatos soportados), evitando duplicados.</summary>
    public int AddPaths(IEnumerable<string> paths)
    {
        var added = 0;
        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;
            var full = Path.GetFullPath(rawPath);

            if (Directory.Exists(full))
            {
                foreach (var file in DocumentConverterService.EnumerateSupportedFiles(full))
                {
                    if (TryAddFile(file)) added++;
                }
            }
            else if (File.Exists(full) && DocumentConverterService.IsSupported(full))
            {
                if (TryAddFile(full)) added++;
            }
        }
        UpdateSummary();
        return added;
    }

    bool TryAddFile(string fullPath)
    {
        if (Items.Any(i => string.Equals(i.SourcePath, fullPath, PathComparison))) return false;
        Items.Add(new ConvertFileItem(fullPath));
        return true;
    }

    [RelayCommand]
    void RemoveItem(ConvertFileItem? item)
    {
        if (item is null || IsConverting) return;
        Items.Remove(item);
    }

    [RelayCommand]
    void ClearAll()
    {
        if (IsConverting) return;
        Items.Clear();
        ProgressValue = 0;
        ProgressMax = 1;
        UpdateSummary();
    }

    [RelayCommand]
    void OpenItem(ConvertFileItem? item)
    {
        if (item is null || !item.CanOpen) return;
        if (item.OutputPath is not null && File.Exists(item.OutputPath))
        {
            OpenSavedFile?.Invoke(item.OutputPath);
        }
        else if (item.Markdown is not null)
        {
            OpenGeneratedMarkdown?.Invoke(Path.GetFileNameWithoutExtension(item.FileName) + ".md", item.Markdown);
        }
    }

    [RelayCommand]
    async Task ConvertAllAsync()
    {
        if (!CanConvert) return;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        IsConverting = true;
        CopiedAllNotice = false;
        ProgressValue = 0;
        ProgressMax = Items.Count;

        var options = new ConversionOptions
        {
            CompactTables = CompactForAi,
            StripPdfNoise = CompactForAi,
            OmitImages = CompactForAi,
            CompactWhitespace = CompactForAi,
            IncludeSlideNotes = IncludeSlideNotes,
            IncludeSourceHeader = false,
        };

        var openedAny = false;

        try
        {
            if (IsCustomFolderMode && !string.IsNullOrWhiteSpace(CustomOutputFolder))
            {
                Directory.CreateDirectory(CustomOutputFolder);
            }

            foreach (var item in Items.ToList())
            {
                ct.ThrowIfCancellationRequested();

                item.Status = ConvertFileStatus.Converting;
                item.ErrorMessage = null;
                item.WarningText = null;
                SummaryText = $"Convirtiendo {item.FileName} ({ProgressValue + 1}/{Items.Count})…";

                try
                {
                    var result = await DocumentConverterService.ConvertAsync(item.SourcePath, options, ct);
                    item.Markdown = result.Markdown;
                    item.EstimatedTokens = result.EstimatedTokens;
                    item.WarningText = result.Warnings.Count > 0 ? string.Join(" ", result.Warnings) : null;

                    if (OutputMode != ConvertOutputMode.OpenInViewerOnly)
                    {
                        var folder = OutputMode == ConvertOutputMode.CustomFolder ? CustomOutputFolder : null;
                        var outPath = DocumentConverterService.ResolveOutputPath(item.SourcePath, folder, OverwriteExisting);
                        await File.WriteAllTextAsync(outPath, result.Markdown, Encoding.UTF8, ct);
                        item.OutputPath = outPath;
                    }
                    else
                    {
                        item.OutputPath = null;
                    }

                    item.Status = ConvertFileStatus.Done;

                    if (OpenWhenDone && !openedAny)
                    {
                        openedAny = true;
                        OpenItem(item);
                    }
                }
                catch (OperationCanceledException)
                {
                    item.Status = ConvertFileStatus.Pending;
                    throw;
                }
                catch (Exception ex)
                {
                    item.ErrorMessage = ex.Message;
                    item.Status = ConvertFileStatus.Error;
                }
                finally
                {
                    ProgressValue++;
                    OnPropertyChanged(nameof(HasConvertedItems));
                }
            }
        }
        catch (OperationCanceledException)
        {
            SummaryText = "Conversión cancelada.";
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsConverting = false;
            OnPropertyChanged(nameof(HasConvertedItems));
            UpdateSummary();
        }
    }

    public void CancelConversion() => _cts?.Cancel();

    /// <summary>Une todos los Markdown convertidos con encabezados mínimos para pegar en una IA de una sola vez.</summary>
    public string BuildCombinedMarkdown()
    {
        var converted = Items.Where(i => i.CanCopy).ToList();
        if (converted.Count == 0) return string.Empty;
        if (converted.Count == 1) return converted[0].Markdown!;

        var sb = new StringBuilder();
        for (var idx = 0; idx < converted.Count; idx++)
        {
            var item = converted[idx];
            if (idx > 0) sb.Append("\n\n---\n\n");
            sb.Append("# ").Append(item.FileName).Append("\n\n").Append(item.Markdown);
        }
        return sb.ToString();
    }

    void UpdateSummary()
    {
        if (IsConverting) return;
        if (Items.Count == 0)
        {
            SummaryText = "Agrega o arrastra archivos PDF, Word, PowerPoint o Excel.";
            return;
        }

        var done = Items.Count(i => i.Status == ConvertFileStatus.Done);
        var errors = Items.Count(i => i.Status == ConvertFileStatus.Error);
        var totalTokens = Items.Where(i => i.Status == ConvertFileStatus.Done).Sum(i => i.EstimatedTokens);

        if (done == 0 && errors == 0)
        {
            SummaryText = $"{Items.Count} {(Items.Count == 1 ? "archivo listo" : "archivos listos")} para convertir.";
            return;
        }

        var parts = new List<string> { $"{done}/{Items.Count} {(done == 1 ? "convertido" : "convertidos")}" };
        if (totalTokens > 0) parts.Add($"Total: {TokenEstimator.FormatTokens(totalTokens)}");
        if (errors > 0) parts.Add($"{errors} con error");
        SummaryText = string.Join(" · ", parts);
    }
}
