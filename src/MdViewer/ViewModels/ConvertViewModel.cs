using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdViewer.Conversion;

namespace MdViewer.ViewModels;

public enum ConvertFileStatus
{
    Pending,
    Converting,
    Error,
}

public partial class ConvertFileItem : ObservableObject
{
    static readonly CultureInfo EsCulture = CultureInfo.GetCultureInfo("es");

    public string SourcePath { get; }
    public string FileName { get; }
    public string FormatBadge { get; }
    public string SourceSizeText { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsError))]
    public partial ConvertFileStatus Status { get; set; } = ConvertFileStatus.Pending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? ErrorMessage { get; set; }

    public bool IsError => Status == ConvertFileStatus.Error;

    public string StatusText => Status switch
    {
        ConvertFileStatus.Pending => "Pendiente",
        ConvertFileStatus.Converting => "Importando…",
        ConvertFileStatus.Error => string.IsNullOrWhiteSpace(ErrorMessage) ? "Error" : $"Error: {ErrorMessage}",
        _ => string.Empty,
    };

    public ConvertFileItem(string sourcePath)
        : this(Path.GetFullPath(sourcePath), null)
    {
    }

    internal ConvertFileItem(string fullPath, long? knownBytes)
    {
        SourcePath = fullPath;
        FileName = Path.GetFileName(fullPath);
        FormatBadge = Path.GetExtension(fullPath).TrimStart('.').ToUpperInvariant();
        var bytes = knownBytes ?? (File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0);
        SourceSizeText = FormatBytes(bytes);
    }

    static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{(bytes / 1024.0).ToString("0.#", EsCulture)} KB";
        return $"{(bytes / (1024.0 * 1024.0)).ToString("0.##", EsCulture)} MB";
    }
}

public partial class ConvertViewModel : ObservableObject
{
    static readonly StringComparer PathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    CancellationTokenSource? _cts;
    readonly HashSet<string> _queuedPaths = new(PathComparer);
    bool _bulkUpdating;

    public ObservableCollection<ConvertFileItem> Items { get; } = [];

    [ObservableProperty]
    public partial bool CompactForAi { get; set; } = true;

    [ObservableProperty]
    public partial bool IncludeSlideNotes { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConvert))]
    public partial bool IsConverting { get; set; }

    [ObservableProperty]
    public partial int ProgressValue { get; set; }

    [ObservableProperty]
    public partial int ProgressMax { get; set; } = 1;

    const string EmptyQueuePrompt = "Agrega o arrastra documentos (PDF, Office, OpenDocument, RTF, CSV, HTML, JSON o XML).";

    [ObservableProperty]
    public partial string SummaryText { get; set; } = EmptyQueuePrompt;

    public bool HasItems => Items.Count > 0;
    public bool CanConvert => !IsConverting && Items.Count > 0;

    /// <summary>Se invoca cuando un archivo se convierte en memoria (nombre original, markdown generado, avisos).</summary>
    public Action<string, string, IReadOnlyList<string>>? OnFileConverted { get; set; }

    /// <summary>Se invoca al terminar el lote (cantidad convertida, avisos/errores acumulados).</summary>
    public Action<int, IReadOnlyList<string>>? OnBatchFinished { get; set; }

    public ConvertViewModel()
    {
        Items.CollectionChanged += (_, _) =>
        {
            if (_bulkUpdating) return;
            NotifyQueueChanged();
        };
    }

    void NotifyQueueChanged()
    {
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(CanConvert));
        UpdateSummary();
    }

    /// <summary>Agrega archivos o carpetas (buscando recursivamente formatos soportados), evitando duplicados.</summary>
    public int AddPaths(IEnumerable<string> paths)
    {
        var entries = CollectSupportedEntries(paths, _queuedPaths);
        return AppendCollectedEntries(entries);
    }

    /// <summary>Enumera archivos y carpetas en segundo plano sin bloquear el hilo de interfaz.</summary>
    public async Task<int> AddPathsAsync(IEnumerable<string> paths)
    {
        var rawPaths = paths as IReadOnlyList<string> ?? paths.ToList();
        if (rawPaths.Count == 0) return 0;

        var existingSnapshot = new HashSet<string>(_queuedPaths, PathComparer);
        var entries = await Task.Run(() => CollectSupportedEntries(rawPaths, existingSnapshot));
        return AppendCollectedEntries(entries);
    }

    static List<(string FullPath, long Length)> CollectSupportedEntries(
        IEnumerable<string> paths,
        HashSet<string> knownPaths)
    {
        var entries = new List<(string FullPath, long Length)>();
        var seen = new HashSet<string>(knownPaths, PathComparer);

        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;
            var full = Path.GetFullPath(rawPath);

            if (Directory.Exists(full))
            {
                foreach (var file in DocumentConverterService.EnumerateSupportedFiles(full))
                {
                    if (!seen.Add(file)) continue;
                    entries.Add((file, TryGetLength(file)));
                }
            }
            else if (DocumentConverterService.IsSupported(full))
            {
                var info = new FileInfo(full);
                if (info.Exists && seen.Add(full))
                {
                    entries.Add((full, info.Length));
                }
            }
        }
        return entries;
    }

    static long TryGetLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    int AppendCollectedEntries(List<(string FullPath, long Length)> entries)
    {
        if (entries.Count == 0) return 0;

        var added = 0;
        _bulkUpdating = true;
        try
        {
            foreach (var (fullPath, length) in entries)
            {
                if (!_queuedPaths.Add(fullPath)) continue;
                Items.Add(new ConvertFileItem(fullPath, length));
                added++;
            }
        }
        finally
        {
            _bulkUpdating = false;
        }

        if (added > 0) NotifyQueueChanged();
        return added;
    }

    [RelayCommand]
    void RemoveItem(ConvertFileItem? item)
    {
        if (item is null || IsConverting) return;
        _queuedPaths.Remove(item.SourcePath);
        Items.Remove(item);
    }

    [RelayCommand]
    void ClearAll()
    {
        if (IsConverting) return;
        _bulkUpdating = true;
        try
        {
            _queuedPaths.Clear();
            Items.Clear();
        }
        finally
        {
            _bulkUpdating = false;
        }
        ProgressValue = 0;
        ProgressMax = 1;
        NotifyQueueChanged();
    }

    [RelayCommand]
    async Task ConvertAllAsync()
    {
        if (!CanConvert) return;

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        IsConverting = true;
        ProgressValue = 0;
        ProgressMax = Items.Count;

        var options = new ConversionOptions
        {
            CompactTables = CompactForAi,
            StripPdfNoise = CompactForAi,
            OmitImages = CompactForAi,
            CompactWhitespace = CompactForAi,
            IncludeSlideNotes = IncludeSlideNotes,
        };

        var convertedCount = 0;
        var notices = new List<string>();
        var succeeded = new List<ConvertFileItem>();

        try
        {
            foreach (var item in Items.ToList())
            {
                ct.ThrowIfCancellationRequested();

                item.Status = ConvertFileStatus.Converting;
                item.ErrorMessage = null;
                SummaryText = $"Importando {item.FileName} ({ProgressValue + 1}/{Items.Count})…";

                try
                {
                    var result = await DocumentConverterService.ConvertAsync(item.SourcePath, options, ct);
                    succeeded.Add(item);
                    convertedCount++;

                    foreach (var warning in result.Warnings)
                    {
                        notices.Add($"{item.FileName}: {warning}");
                    }

                    OnFileConverted?.Invoke(item.FileName, result.Markdown, result.Warnings);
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
                    notices.Add($"{item.FileName}: {ex.Message}");
                }
                finally
                {
                    ProgressValue++;
                }
            }

            _bulkUpdating = true;
            try
            {
                foreach (var item in succeeded)
                {
                    _queuedPaths.Remove(item.SourcePath);
                    Items.Remove(item);
                }
            }
            finally
            {
                _bulkUpdating = false;
            }
            if (succeeded.Count > 0) NotifyQueueChanged();
        }
        catch (OperationCanceledException)
        {
            _bulkUpdating = true;
            try
            {
                foreach (var item in succeeded)
                {
                    _queuedPaths.Remove(item.SourcePath);
                    Items.Remove(item);
                }
            }
            finally
            {
                _bulkUpdating = false;
            }
            if (succeeded.Count > 0) NotifyQueueChanged();
            SummaryText = "Importación cancelada.";
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            IsConverting = false;
            UpdateSummary();
            OnBatchFinished?.Invoke(convertedCount, notices);
        }
    }

    public void CancelConversion() => _cts?.Cancel();

    public void ResetProgress()
    {
        if (IsConverting) return;
        ProgressValue = 0;
        ProgressMax = 1;
    }

    void UpdateSummary()
    {
        if (IsConverting) return;
        if (Items.Count == 0)
        {
            SummaryText = EmptyQueuePrompt;
            return;
        }

        var errors = Items.Count(i => i.Status == ConvertFileStatus.Error);
        if (errors == 0)
        {
            SummaryText = $"{Items.Count} {(Items.Count == 1 ? "archivo listo" : "archivos listos")} para importar.";
            return;
        }

        SummaryText = $"{Items.Count} {(Items.Count == 1 ? "archivo" : "archivos")} en cola · {errors} con error";
    }
}
