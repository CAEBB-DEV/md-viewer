using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MdViewer.ViewModels;

/// <summary>
/// Observa en segundo plano únicamente la carpeta del archivo abierto en disco para detectar ediciones externas
/// (guardado directo o atómico mediante archivo temporal + renombrado) sin sondeos periódicos.
/// </summary>
internal sealed class ActiveFileWatcher : IDisposable
{
    static readonly StringComparison PathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    readonly object _sync = new();
    readonly Func<TimeSpan> _getDebounceDelay;
    readonly Action<string> _onFileChanged;

    FileSystemWatcher? _watcher;
    string? _watchedDir;
    string? _watchedFileName;
    string? _watchedFullPath;
    CancellationTokenSource? _debounceCts;
    bool _disposed;

    public ActiveFileWatcher(Func<TimeSpan> getDebounceDelay, Action<string> onFileChanged)
    {
        _getDebounceDelay = getDebounceDelay;
        _onFileChanged = onFileChanged;
    }

    public void Watch(string? fullPath)
    {
        lock (_sync)
        {
            if (_disposed) return;

            if (string.IsNullOrEmpty(fullPath))
            {
                StopLocked();
                return;
            }

            string? dir;
            string? fileName;
            try
            {
                dir = Path.GetDirectoryName(fullPath);
                fileName = Path.GetFileName(fullPath);
            }
            catch (ArgumentException)
            {
                StopLocked();
                return;
            }

            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName) || !Directory.Exists(dir))
            {
                StopLocked();
                return;
            }

            // Si el nuevo archivo vive en la misma carpeta ya vigilada, reutilizamos el descriptor del sistema.
            if (_watcher is not null && string.Equals(_watchedDir, dir, PathComparison))
            {
                CancelDebounceLocked();
                _watchedFileName = fileName;
                _watchedFullPath = fullPath;
                return;
            }

            StopLocked();

            try
            {
                var watcher = new FileSystemWatcher(dir)
                {
                    // Filter = "*" captura guardados atómicos (archivo temporal + Rename hacia el destino).
                    Filter = "*",
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                };
                watcher.Changed += OnFsEvent;
                watcher.Created += OnFsEvent;
                watcher.Renamed += OnRenamedEvent;
                watcher.Error += OnErrorEvent;
                watcher.EnableRaisingEvents = true;

                _watcher = watcher;
                _watchedDir = dir;
                _watchedFileName = fileName;
                _watchedFullPath = fullPath;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException or ArgumentException)
            {
                StopLocked();
            }
        }
    }

    void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        lock (_sync)
        {
            if (_disposed || _watchedFileName is null || _watchedFullPath is null) return;
            if (!string.Equals(e.Name, _watchedFileName, PathComparison)) return;
            ScheduleDebouncedLocked(_watchedFullPath);
        }
    }

    void OnRenamedEvent(object sender, RenamedEventArgs e)
    {
        lock (_sync)
        {
            if (_disposed || _watchedFileName is null || _watchedFullPath is null) return;
            if (!string.Equals(e.Name, _watchedFileName, PathComparison)) return;
            ScheduleDebouncedLocked(_watchedFullPath);
        }
    }

    void OnErrorEvent(object sender, ErrorEventArgs e)
    {
        lock (_sync)
        {
            if (_disposed || _watchedFullPath is null) return;
            ScheduleDebouncedLocked(_watchedFullPath);
        }
    }

    void ScheduleDebouncedLocked(string targetPath)
    {
        CancelDebounceLocked();
        var cts = _debounceCts = new CancellationTokenSource();
        _ = DebounceAndNotifyAsync(targetPath, _getDebounceDelay(), cts);
    }

    async Task DebounceAndNotifyAsync(string targetPath, TimeSpan delay, CancellationTokenSource cts)
    {
        try
        {
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        bool shouldNotify;
        lock (_sync)
        {
            shouldNotify = !_disposed
                && !cts.IsCancellationRequested
                && string.Equals(_watchedFullPath, targetPath, PathComparison);
        }

        if (shouldNotify)
            _onFileChanged(targetPath);
    }

    void CancelDebounceLocked()
    {
        if (_debounceCts is null) return;
        try { _debounceCts.Cancel(); }
        catch (ObjectDisposedException) { }
        _debounceCts.Dispose();
        _debounceCts = null;
    }

    void StopLocked()
    {
        CancelDebounceLocked();
        if (_watcher is not null)
        {
            _watcher.Changed -= OnFsEvent;
            _watcher.Created -= OnFsEvent;
            _watcher.Renamed -= OnRenamedEvent;
            _watcher.Error -= OnErrorEvent;
            try
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Dispose();
            }
            catch (Exception e) when (e is ObjectDisposedException or IOException)
            {
            }
            _watcher = null;
        }
        _watchedDir = null;
        _watchedFileName = null;
        _watchedFullPath = null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            StopLocked();
        }
    }
}
