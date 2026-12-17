using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MdViewer.ViewModels;

public enum UnsavedChoice { Save, Discard, Cancel }

public readonly record struct EditorStatus(
    int Line,
    int Column,
    int LineCount,
    int CharacterCount,
    int SelectedCharacters,
    int SelectedLines);

/// <summary>
/// Explorador y documento mostrado. Como las pestañas de VS Code: "Archivos" lista los archivos abiertos, cada uno
/// con sus propios cambios sin guardar. Un clic en "Carpetas" abre una vista previa que no se lista; pasa a
/// "Archivos" con doble clic o al editarla, y la siguiente vista previa la reemplaza.
/// </summary>
public partial class MainViewModel : ObservableObject, IDisposable
{
    /// <summary>Carpetas y archivos abiertos del explorador, una ruta por línea.</summary>
    static readonly string ListPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MdViewer", "explorador.txt");

    static readonly StringComparison PathComparison =
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    static readonly StringComparer PathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    static readonly CultureInfo EsCulture = CultureInfo.GetCultureInfo("es");

    const int MaxPreviewCache = 16;
    readonly Dictionary<string, FsNode> _previewCache = new(PathComparer);

    /// <summary>Documento mostrado: uno de <see cref="Files"/> o la vista previa (abierto desde "Carpetas").</summary>
    volatile FsNode? _active;

    /// <summary>Archivos abiertos (sección superior del explorador).</summary>
    public ObservableCollection<FsNode> Files { get; } = [];

    /// <summary>Carpetas agregadas (sección inferior del explorador).</summary>
    public ObservableCollection<FsNode> Folders { get; } = [];

    /// <summary>Documento actualmente mostrado (abierto o vista previa).</summary>
    public FsNode? ActiveNode => _active;

    /// <summary>Notifica al host del editor si el archivo en disco cambió por fuera.</summary>
    public Action<FsNode, string>? ExternalContentReloaded { get; set; }

    /// <summary>Lee bajo demanda el texto actual del editor sin copiarlo en cada pulsación de tecla.</summary>
    public Func<FsNode, string?>? ReadEditorText { get; set; }

    /// <summary>Ejecuta actualizaciones de propiedades observables en el hilo de la interfaz cuando hay ventana activa.</summary>
    public Action<Action>? DispatchToUi { get; set; }

    [ObservableProperty]
    public partial FsNode? SelectedFile { get; set; }

    /// <summary>Elemento seleccionado en el árbol de carpetas (la carpeta raíz o algo dentro de ella).</summary>
    [ObservableProperty]
    public partial FsNode? SelectedFolderItem { get; set; }

    /// <summary>Texto que se muestra en la vista; se actualiza al salir del modo edición.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NativeMarkdown))]
    public partial string Markdown { get; set; } = "";

    /// <summary>El documento tiene HTML: se muestra con el visor web (si no, con el nativo, que es más rápido).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNativeViewer), nameof(ShowWebViewer), nameof(NativeMarkdown))]
    public partial bool UsesHtml { get; set; }

    /// <summary>No hay navegador del sistema disponible: todo se muestra con el visor nativo.</summary>
    [ObservableProperty]
    public partial bool WebViewerUnavailable { get; set; }

    partial void OnMarkdownChanged(string value)
    {
        UpdateCharacterSummary();
        if (WebViewerUnavailable)
        {
            UsesHtml = false;
            return;
        }
        if (_active is not null && ReferenceEquals(_active.HtmlCheckedContent, value))
        {
            UsesHtml = _active.CachedUsesHtml;
            return;
        }
        var uses = MarkdownHtml.ContainsHtml(value);
        if (_active is not null)
        {
            _active.HtmlCheckedContent = value;
            _active.CachedUsesHtml = uses;
        }
        UsesHtml = uses;
    }
    partial void OnWebViewerUnavailableChanged(bool value) => UsesHtml = false;

    /// <summary>Contenido del visor nativo: vacío si el documento va al visor web, para no procesarlo dos veces.</summary>
    public string NativeMarkdown => UsesHtml ? "" : Markdown;

    /// <summary>Panel vertical derecho de importación de documentos a Markdown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRightPanelOpen))]
    public partial bool IsConverterOpen { get; set; }

    /// <summary>Conversor en línea de PDF/Office a Markdown.</summary>
    public ConvertViewModel Converter { get; } = new();

    /// <summary>Panel vertical derecho para exportar el documento abierto a otros formatos.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRightPanelOpen))]
    public partial bool IsExportOpen { get; set; }

    public bool IsRightPanelOpen => IsConverterOpen || IsExportOpen;

    public ExportViewModel Exporter { get; } = new();

    partial void OnIsConverterOpenChanged(bool value)
    {
        if (value)
        {
            IsExportOpen = false;
            Converter.ResetProgress();
        }
    }

    partial void OnIsExportOpenChanged(bool value)
    {
        if (value && FileName is null)
        {
            IsExportOpen = false;
            return;
        }
        if (value)
        {
            IsConverterOpen = false;
            if (string.IsNullOrWhiteSpace(Exporter.OutputDirectory) || string.IsNullOrWhiteSpace(Exporter.OutputFileName))
                Exporter.PrepareForDocument(DocumentFolder, FileName);
            else
                Exporter.ClearStatus();
        }
    }

    public bool ShowEmptyState => FileName is null;
    public bool ShowNativeViewer => FileName is not null && !IsEditing && !UsesHtml;
    public bool ShowWebViewer => FileName is not null && !IsEditing && UsesHtml;
    public bool ShowEditor => FileName is not null && IsEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewing), nameof(ShowNativeViewer), nameof(ShowWebViewer), nameof(ShowEditor))]
    public partial bool IsEditing { get; set; }

    /// <summary>Hay un archivo abierto en modo visualización (muestra la barra de ancho de lectura).</summary>
    public bool IsViewing => FileName is not null && !IsEditing;

    string _characterSummary = string.Empty;
    (int Characters, int Words, int Lines) _lastMetrics = (0, 0, 1);
    bool _suppressSummaryUpdate;

    /// <summary>Conteo cacheado de caracteres, palabras y líneas del documento en modo lectura.</summary>
    public string CharacterSummary => _characterSummary;

    EditorStatus _editorStatus = new(1, 1, 1, 0, 0, 0);
    public EditorStatus EditorStatus => _editorStatus;

    string _editorStatsSummary = FormatEditorStats(new(1, 1, 1, 0, 0, 0));
    public string EditorStatsSummary => _editorStatsSummary;

    string _editorPositionSummary = "Ln 1, Col 1";
    public string EditorPositionSummary => _editorPositionSummary;

    void UpdateCharacterSummary()
    {
        if (_suppressSummaryUpdate) return;

        string next;
        if (FileName is null)
        {
            _lastMetrics = (0, 0, 1);
            next = string.Empty;
        }
        else
        {
            _lastMetrics = ComputeDocumentMetrics(Markdown.AsSpan());
            next = FormatDocumentMetrics(_lastMetrics);
        }

        if (!string.Equals(_characterSummary, next, StringComparison.Ordinal))
        {
            _characterSummary = next;
            OnPropertyChanged(nameof(CharacterSummary));
        }
    }

    internal static (int Characters, int Words, int Lines) ComputeDocumentMetrics(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty) return (0, 0, 1);

        var words = 0;
        var lines = 1;
        var inWord = false;

        foreach (var ch in text)
        {
            if (ch == '\n') lines++;
            if (char.IsWhiteSpace(ch))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                inWord = true;
                words++;
            }
        }

        return (text.Length, words, lines);
    }

    static string FormatDocumentMetrics((int Characters, int Words, int Lines) metrics)
    {
        var (chars, words, lines) = metrics;
        return $"{chars.ToString("N0", EsCulture)} {(chars == 1 ? "carácter" : "caracteres")} · " +
               $"{words.ToString("N0", EsCulture)} {(words == 1 ? "palabra" : "palabras")} · " +
               $"{lines.ToString("N0", EsCulture)} {(lines == 1 ? "línea" : "líneas")}";
    }

    static string FormatEditorStats(EditorStatus s)
    {
        var baseStats = $"{s.CharacterCount.ToString("N0", EsCulture)} {(s.CharacterCount == 1 ? "carácter" : "caracteres")} · " +
                        $"{s.LineCount.ToString("N0", EsCulture)} {(s.LineCount == 1 ? "línea" : "líneas")}";
        if (s.SelectedCharacters <= 0) return baseStats;

        var selCount = s.SelectedCharacters.ToString("N0", EsCulture);
        if (s.SelectedLines > 1)
            return $"{baseStats} · {selCount} seleccionados ({s.SelectedLines.ToString("N0", EsCulture)} líneas)";

        return $"{baseStats} · {selCount} {(s.SelectedCharacters == 1 ? "seleccionado" : "seleccionados")}";
    }

    public void UpdateEditorStatus(EditorStatus status)
    {
        var prev = _editorStatus;
        if (prev == status) return;
        _editorStatus = status;

        if (prev.CharacterCount != status.CharacterCount
            || prev.LineCount != status.LineCount
            || prev.SelectedCharacters != status.SelectedCharacters
            || prev.SelectedLines != status.SelectedLines)
        {
            _editorStatsSummary = FormatEditorStats(status);
            OnPropertyChanged(nameof(EditorStatsSummary));
        }

        if (prev.Line != status.Line || prev.Column != status.Column)
        {
            _editorPositionSummary = $"Ln {status.Line}, Col {status.Column}";
            OnPropertyChanged(nameof(EditorPositionSummary));
        }
    }

    public static bool TryParseGoToLine(string? input, int maxLine, out int line, out int column)
    {
        line = 1;
        column = 1;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var span = input.AsSpan().Trim();
        if (span.StartsWith(":")) span = span[1..].TrimStart();
        if (span.IsEmpty) return false;

        var sepIndex = span.IndexOfAny(":, \t".AsSpan());
        var lineSpan = sepIndex < 0 ? span : span[..sepIndex];
        if (!int.TryParse(lineSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedLine) || parsedLine < 1)
            return false;

        var parsedCol = 1;
        if (sepIndex >= 0)
        {
            var rest = span[(sepIndex + 1)..].TrimStart(":, \t");
            if (!rest.IsEmpty &&
                (!int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out parsedCol) || parsedCol < 1))
                return false;
        }

        line = Math.Clamp(parsedLine, 1, Math.Max(1, maxLine));
        column = Math.Max(1, parsedCol);
        return true;
    }

    /// <summary>El documento mostrado tiene cambios sin guardar.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    public partial bool IsDirty { get; set; }

    /// <summary>Guardar: hay cambios, o es un documento nuevo (aunque esté vacío) que aún no tiene archivo.</summary>
    public bool CanSave => IsDirty || _active?.IsUntitled == true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    [NotifyPropertyChangedFor(nameof(HasDocument), nameof(IsViewing), nameof(CanRevealActive))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState), nameof(ShowNativeViewer), nameof(ShowWebViewer), nameof(ShowEditor))]
    public partial string? FileName { get; set; }

    partial void OnFileNameChanged(string? value) => UpdateCharacterSummary();

    public bool HasDocument => FileName is not null;

    public bool CanRevealActive => _active is { IsUntitled: false };

    /// <summary>Carpeta del archivo abierto: base para las imágenes con ruta relativa (logo.png, docs/captura.png).</summary>
    public string? DocumentFolder => _active is null || _active.IsUntitled ? null : Path.GetDirectoryName(_active.FullPath);

    internal TimeSpan ErrorAutoDismissDelay { get; set; } = TimeSpan.FromSeconds(5);
    internal TimeSpan ExternalReloadDebounceDelay { get; set; } = TimeSpan.FromMilliseconds(200);
    CancellationTokenSource? _errorTimerCts;
    CancellationTokenSource? _externalReloadCts;
    ActiveFileWatcher? _fileWatcher;
    DateTime? _conflictNotifiedUtc;
    long _conflictNotifiedLength = -1;

    [ObservableProperty]
    public partial string? Error { get; set; }

    partial void OnErrorChanged(string? value)
    {
        _errorTimerCts?.Cancel();
        _errorTimerCts?.Dispose();
        _errorTimerCts = null;

        if (string.IsNullOrEmpty(value) || ErrorAutoDismissDelay <= TimeSpan.Zero) return;

        var cts = _errorTimerCts = new CancellationTokenSource();
        _ = AutoDismissErrorAsync(value, cts.Token);
    }

    async Task AutoDismissErrorAsync(string expectedError, CancellationToken ct)
    {
        try
        {
            await Task.Delay(ErrorAutoDismissDelay, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ReferenceEquals(Error, expectedError))
        {
            Error = null;
        }
    }

    public string Title => FileName is null
        ? "MD Viewer"
        : $"{FsNode.StripMdExtension(FileName)}{(IsDirty ? " •" : "")} - MD Viewer";

    /// <summary>Algún archivo abierto tiene cambios sin guardar (se pregunta al cerrar la app).</summary>
    public bool HasUnsaved => Files.Any(f => f.IsDirty);

    public MainViewModel()
    {
        Converter.OnFileConverted = (fileName, markdown, _) => OpenGeneratedDocument(fileName, markdown);
        Converter.OnBatchFinished = (convertedCount, notices) =>
        {
            if (convertedCount > 0) IsConverterOpen = false;
            if (notices.Count > 0) Error = string.Join(" ", notices);
        };
    }

    /// <summary>
    /// Carga la lista recordada en segundo plano después de mostrar la ventana para no retrasar el arranque.
    /// </summary>
    public async Task LoadSavedExplorerAsync()
    {
        List<(string Path, bool IsFolder)> entries;
        try
        {
            entries = await Task.Run(() =>
            {
                if (!File.Exists(ListPath)) return new List<(string, bool)>();
                return File.ReadAllLines(ListPath)
                    .Where(l => l.Length > 0)
                    .Select(p => (p, Directory.Exists(p)))
                    .ToList();
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = "No se pudo leer la lista del explorador: " + e.Message;
            return;
        }

        var existing = new HashSet<string>(PathComparer);
        foreach (var node in Files)
        {
            if (!string.IsNullOrEmpty(node.FullPath)) existing.Add(node.FullPath);
        }
        foreach (var node in Folders)
        {
            if (!string.IsNullOrEmpty(node.FullPath)) existing.Add(node.FullPath);
        }

        foreach (var (rawPath, isFolder) in entries)
        {
            var fullPath = Path.GetFullPath(rawPath);
            if (!existing.Add(fullPath)) continue;
            var node = FsNode.FromKnownType(fullPath, isFolder);
            (isFolder ? Folders : Files).Add(node);
        }
    }

    /// <summary>Agrega carpetas al explorador (sin duplicados) y guarda la lista.</summary>
    public void AddFolders(IEnumerable<string> paths)
    {
        AddNodes(paths);
        SaveList();
    }

    void AddNodes(IEnumerable<string> paths)
    {
        foreach (var rawPath in paths)
        {
            var path = Path.GetFullPath(rawPath);
            if (Files.Concat(Folders).Any(r => SameNormalizedPath(r.FullPath, path))) continue;
            var node = FsNode.FromPath(path);
            (node.IsFolder ? Folders : Files).Add(node);
        }
    }

    /// <summary>
    /// Archivo abierto desde fuera de la app (Explorador de Windows, "Abrir con", línea de comandos) o un enlace
    /// a otro .md: se agrega a "Archivos" y se muestra.
    /// </summary>
    public void OpenExternal(string path)
    {
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
        {
            Error = "No se encontró el archivo: " + path;
            return;
        }
        OpenFiles([path]);
    }

    /// <summary>
    /// Crear: documento nuevo "Sin título-N.md" en "Archivos", abierto en modo edición. No toca el disco: la
    /// ubicación y el nombre se piden al guardarlo (<see cref="AskSavePath"/>).
    /// </summary>
    public void NewDocument()
    {
        var number = 1;
        while (Files.Any(f => f.IsUntitled && f.Name == $"Sin título-{number}.md")) number++;
        var node = FsNode.Untitled($"Sin título-{number}.md");
        Files.Add(node); // no va a explorador.txt hasta que se guarde (ver SaveList)
        Activate(node);
        IsEditing = true;
    }

    /// <summary>
    /// Abre un documento Markdown generado en memoria (por ejemplo tras importar PDF/Office) sin tocar el disco
    /// hasta que el usuario pulse Guardar.
    /// </summary>
    public void OpenGeneratedDocument(string suggestedFileName, string markdownContent)
    {
        var baseName = Path.GetFileNameWithoutExtension(suggestedFileName);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "Importado";
        var candidate = baseName + ".md";
        var n = 2;
        while (Files.Any(f => f.IsUntitled && string.Equals(f.Name, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{baseName} ({n}).md";
            n++;
        }

        var node = FsNode.Untitled(candidate, markdownContent);
        node.IsDirty = true;
        Files.Add(node);
        Activate(node);
        IsEditing = false;
    }

    /// <summary>Agrega los archivos a "Archivos" y muestra el último.</summary>
    public void OpenFiles(IEnumerable<string> paths)
    {
        FsNode? last = null;
        var addedAny = false;
        foreach (var path in paths.Select(Path.GetFullPath))
        {
            last = FindOpen(path) ?? (IsPreview(path) ? _active! : FsNode.FromKnownType(path, isFolder: false));
            if (Keep(last, save: false)) addedAny = true;
        }
        if (addedAny) SaveList();
        if (last is not null) Activate(last);
    }

    /// <summary>Doble clic en un archivo del explorador: se muestra y queda en "Archivos".</summary>
    public void KeepOpen(FsNode node)
    {
        if (node.IsFolder || !Preview(node.FullPath)) return;
        Keep(_active!);
        SyncSelection();
    }

    FsNode? FindOpen(string normalizedPath) => Files.FirstOrDefault(f => SameNormalizedPath(f.FullPath, normalizedPath));

    bool IsPreview(string path) => _active is not null && !Files.Contains(_active) && SamePath(_active.FullPath, path);

    // Un documento sin título (ruta vacía) no coincide con ninguna ruta
    static bool SamePath(string a, string b) =>
        a.Length > 0 && b.Length > 0 && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), PathComparison);

    static bool SameNormalizedPath(string a, string b) =>
        a.Length > 0 && b.Length > 0 && string.Equals(a, b, PathComparison);

    // Pasa a la lista de "Archivos" (si no estaba)
    bool Keep(FsNode node, bool save = true)
    {
        if (!string.IsNullOrEmpty(node.FullPath)) _previewCache.Remove(node.FullPath);
        if (Files.Contains(node)) return false;
        Files.Add(node);
        if (save) SaveList();
        return true;
    }

    // Muestra un archivo de "Carpetas": el que ya está en "Archivos" (con sus cambios) o una vista previa nueva
    bool Preview(string path)
    {
        if (FindOpen(path) is { } open) return Activate(open);
        if (IsPreview(path)) return true;

        var fullPath = Path.GetFullPath(path);
        if (!_previewCache.TryGetValue(fullPath, out var cached))
        {
            if (_previewCache.Count >= MaxPreviewCache) _previewCache.Clear();
            cached = FsNode.FromKnownType(fullPath, isFolder: false);
            _previewCache[fullPath] = cached;
        }
        return Activate(cached);
    }

    /// <summary>Muestra el archivo. Devuelve false si no se pudo leer.</summary>
    bool Activate(FsNode node)
    {
        if (node != _active)
        {
            if (!Load(node)) return false;
            var sameName = string.Equals(FileName, node.Name, StringComparison.Ordinal);
            _active = node;
            UpdateActiveFileWatch(node);
            _suppressSummaryUpdate = true;
            try
            {
                FileName = node.Name;
                IsDirty = node.IsDirty;
                IsEditing = node.IsEditing;
                Markdown = node.Content ?? "";
            }
            finally
            {
                _suppressSummaryUpdate = false;
            }
            UpdateCharacterSummary();
            UpdateEditorStatus(new(1, 1, _lastMetrics.Lines, _lastMetrics.Characters, 0, 0));
            Error = null;
            OnPropertyChanged(nameof(ActiveNode));
            OnPropertyChanged(nameof(DocumentFolder));
            OnPropertyChanged(nameof(CanSave));
            if (sameName) OnPropertyChanged(nameof(CanRevealActive));
            SaveCommand.NotifyCanExecuteChanged();
            Exporter.PrepareForDocument(DocumentFolder, FileName);
        }
        SyncSelection();
        return true;
    }

    // Lee el archivo del disco, salvo que tenga cambios sin guardar o que fecha y tamaño en disco coincidan
    bool Load(FsNode node)
    {
        if (node.Content is not null && (node.IsDirty || node.IsUntitled)) return true;

        FileInfo info;
        try
        {
            info = new FileInfo(node.FullPath);
            if (!info.Exists)
            {
                Error = "No se encontró el archivo: " + node.FullPath;
                return false;
            }
            if (node.Content is not null &&
                node.LastWriteUtc == info.LastWriteTimeUtc &&
                node.FileLength == info.Length)
            {
                return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = e.Message;
            return false;
        }

        string text;
        try { text = File.ReadAllText(node.FullPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = e.Message;
            return false;
        }
        node.LastWriteUtc = info.LastWriteTimeUtc;
        node.FileLength = info.Length;
        if (node.Content is null)
        {
            node.Content = text;
        }
        else if (node.Content != text)
        {
            node.Content = text;
            node.IsDirty = false;
            node.HtmlCheckedContent = null;
            ExternalContentReloaded?.Invoke(node, text);
        }
        return true;
    }

    /// <summary>Marca un archivo como modificado desde el editor sin copiar todo el texto en cada tecla.</summary>
    public void MarkNodeDirty(FsNode node) => MarkDirty(node);

    /// <summary>Actualiza el contenido en memoria tras una edición del usuario y marca el archivo como pendiente.</summary>
    public void NotifyNodeEdited(FsNode node, string newText)
    {
        node.Content = newText;
        MarkDirty(node);
    }

    /// <summary>Devuelve el contenido más reciente del documento activo (sincronizando el editor si está abierto).</summary>
    public string GetActiveContent() =>
        _active is null ? Markdown : SyncAndGetContent(_active);

    /// <summary>Abre (si hace falta) un archivo del explorador y lo pasa a modo edición.</summary>
    public void OpenAndEdit(FsNode node)
    {
        if (node.IsFolder) return;
        if (Files.Contains(node))
        {
            if (!Activate(node)) return;
        }
        else if (!Preview(node.FullPath) || _active is null)
        {
            return;
        }
        else
        {
            Keep(_active);
            SyncSelection();
        }

        if (_active is not null && (ReferenceEquals(_active, node) || SameNormalizedPath(_active.FullPath, node.FullPath)))
            IsEditing = true;
    }

    /// <summary>Devuelve el texto Markdown de un nodo de archivo para copiarlo (desde memoria o disco).</summary>
    public string? GetNodeContentForCopy(FsNode node)
    {
        if (node.IsFolder) return null;
        if (ReadEditorText?.Invoke(node) is { } editorText) return editorText;
        if (node.Content is not null) return node.Content;
        if (node.IsUntitled || !File.Exists(node.FullPath)) return null;

        try { return File.ReadAllText(node.FullPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = e.Message;
            return null;
        }
    }

    string SyncAndGetContent(FsNode node)
    {
        if (ReadEditorText?.Invoke(node) is { } editorText)
        {
            node.Content = editorText;
        }
        return node.Content ?? "";
    }

    void MarkDirty(FsNode node)
    {
        node.IsDirty = true;
        if (node == _active) IsDirty = true;
    }

    // La selección de "Archivos" sigue al documento mostrado; si está ahí, se quita la de "Carpetas" (así un
    // nuevo clic en ese archivo de "Carpetas" vuelve a funcionar)
    void SyncSelection() => WithoutOpening(() =>
    {
        SelectedFile = _active is not null && Files.Contains(_active) ? _active : null;
        if (SelectedFile is not null) SelectedFolderItem = null;
    });

    /// <summary>
    /// Botón ✕ de una fila o Supr: cierra un archivo de "Archivos" (preguntando si tiene cambios) o saca de la
    /// lista la carpeta raíz que contiene <paramref name="node"/>. No toca el disco.
    /// </summary>
    [RelayCommand]
    Task CloseItem(FsNode? node)
    {
        if (node is null) return Task.CompletedTask;
        if (Files.Contains(node)) return CloseFileAsync(node);
        if (Folders.FirstOrDefault(f => IsUnder(node.FullPath, f.FullPath)) is { } root)
        {
            Folders.Remove(root);
            SaveList();
            // La vista previa (nunca tiene cambios: editarla la pasa a "Archivos") se cierra con su carpeta
            if (_active is not null && IsPreview(_active.FullPath) && IsUnder(_active.FullPath, root.FullPath)) CloseDocument();
        }
        return Task.CompletedTask;
    }

    /// <summary>Botón ✕ de la barra superior: cierra el documento mostrado y lo quita de "Archivos".</summary>
    [RelayCommand]
    Task CloseView()
    {
        if (_active is null) return Task.CompletedTask;
        if (Files.Contains(_active)) return CloseFileAsync(_active);
        CloseDocument();
        return Task.CompletedTask;
    }

    // Si se cierra el documento mostrado, pasa al archivo vecino de la lista (como al cerrar una pestaña)
    async Task CloseFileAsync(FsNode node)
    {
        if (!await ConfirmSaveAsync(node)) return;
        var index = Files.IndexOf(node);
        Files.Remove(node);
        SaveList();
        node.Content = null;
        node.EditorDocument = null;
        node.LastWriteUtc = null;
        node.FileLength = -1;
        node.HtmlCheckedContent = null;
        node.IsDirty = false;
        node.IsEditing = false;
        if (node != _active)
        {
            SyncSelection();
            return;
        }
        var next = Files.Count == 0 ? null : Files[Math.Min(index, Files.Count - 1)];
        if (next is null || !Activate(next)) CloseDocument();
    }

    static bool IsUnder(string path, string root)
    {
        path = Path.GetFullPath(path);
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return path.Equals(root, PathComparison) || path.StartsWith(root + Path.DirectorySeparatorChar, PathComparison);
    }

    // Se quita la selección para que un clic en el archivo lo vuelva a abrir
    void CloseDocument()
    {
        _active = null;
        UpdateActiveFileWatch(null);
        WithoutOpening(() => { SelectedFile = null; SelectedFolderItem = null; });
        _suppressSummaryUpdate = true;
        try
        {
            FileName = null;
            IsExportOpen = false;
            IsEditing = false;
            IsDirty = false;
            Markdown = "";
        }
        finally
        {
            _suppressSummaryUpdate = false;
        }
        UpdateCharacterSummary();
        UpdateEditorStatus(new(1, 1, 1, 0, 0, 0));
        OnPropertyChanged(nameof(ActiveNode));
        OnPropertyChanged(nameof(DocumentFolder));
        OnPropertyChanged(nameof(CanSave));
        SaveCommand.NotifyCanExecuteChanged();
    }

    void SaveList()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ListPath)!);
            File.WriteAllLines(ListPath, Files.Concat(Folders).Where(r => !r.IsUntitled).Select(r => r.FullPath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = "No se pudo guardar la lista del explorador: " + e.Message;
        }
    }

    /// <summary>La vista pregunta qué hacer con los cambios sin guardar (recibe el nombre del archivo).</summary>
    public Func<string, Task<UnsavedChoice>>? ConfirmUnsaved { get; set; }

    bool _revertingSelection;

    partial void OnSelectedFileChanged(FsNode? oldValue, FsNode? newValue)
    {
        if (_revertingSelection || newValue is null) return;
        if (!Activate(newValue)) WithoutOpening(() => SelectedFile = oldValue);
    }

    // Un archivo de "Carpetas" se muestra como vista previa (no pasa a "Archivos" con un solo clic)
    partial void OnSelectedFolderItemChanged(FsNode? oldValue, FsNode? newValue)
    {
        if (_revertingSelection || newValue is null || newValue.IsFolder) return;
        if (!Preview(newValue.FullPath)) WithoutOpening(() => SelectedFolderItem = oldValue);
    }

    void WithoutOpening(Action changeSelection)
    {
        _revertingSelection = true;
        changeSelection();
        _revertingSelection = false;
    }

    /// <summary>
    /// Antes de cerrar un archivo con cambios: true si el usuario eligió guardar (y se guardó) o no guardar.
    /// False si canceló o falló el guardado.
    /// </summary>
    async Task<bool> ConfirmSaveAsync(FsNode node)
    {
        if (!node.IsDirty || ConfirmUnsaved is null) return true;
        return await ConfirmUnsaved(node.Name) switch
        {
            UnsavedChoice.Save => await SaveAsync(node),
            UnsavedChoice.Discard => true,
            _ => false,
        };
    }

    /// <summary>Al cerrar la app: pregunta por cada archivo con cambios (mostrándolo). False si se canceló.</summary>
    public async Task<bool> ConfirmCloseAllAsync()
    {
        foreach (var node in Files.Where(f => f.IsDirty).ToList())
        {
            Activate(node);
            if (!await ConfirmSaveAsync(node)) return false;
        }
        return true;
    }

    partial void OnIsEditingChanged(bool value)
    {
        if (_active is null) return;
        _active.IsEditing = value;
        if (value)
        {
            Keep(_active); // editar una vista previa la deja en "Archivos"
            SyncSelection();
        }
        else Markdown = SyncAndGetContent(_active);
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    async Task Save()
    {
        if (_active is not null) await SaveAsync(_active);
    }

    public Task<bool> SaveNodeAsync(FsNode node) => SaveAsync(node);

    /// <summary>La vista pide dónde guardar un documento nuevo (recibe el nombre sugerido; null si se canceló).</summary>
    public Func<string, Task<string?>>? AskSavePath { get; set; }

    // Un documento nuevo pide ubicación y nombre (siempre .md) y pasa a ser ese archivo; los demás se guardan directo
    async Task<bool> SaveAsync(FsNode node)
    {
        if (!node.IsUntitled) return TrySave(node);
        if (AskSavePath is null || await AskSavePath(node.Name) is not { } chosen) return false;
        var path = Path.GetFullPath(chosen);
        if (!path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            path += ".md";
            // El diálogo confirmó reemplazar el nombre sin extensión, no este
            if (File.Exists(path))
            {
                Error = "Ya existe un archivo con ese nombre: " + path;
                return false;
            }
        }
        var text = SyncAndGetContent(node);
        try { File.WriteAllText(path, text); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = "No se pudo guardar: " + e.Message;
            return false;
        }
        // Si ese archivo ya estaba abierto, se reemplaza por este (se acaba de sobrescribir)
        var replacedActive = false;
        if (FindOpen(path) is { } previous)
        {
            replacedActive = previous == _active;
            Files.Remove(previous);
        }
        node.AssignPath(path);
        UpdateFileStamp(node, path);
        if (node == _active) UpdateActiveFileWatch(node);
        node.IsDirty = false;
        SaveList();
        Error = null;
        if (replacedActive)
        {
            _active = null;
            Activate(node);
        }
        else if (node == _active)
        {
            FileName = node.Name;
            IsDirty = false;
            OnPropertyChanged(nameof(DocumentFolder));
            OnPropertyChanged(nameof(CanSave));
            OnPropertyChanged(nameof(CanRevealActive));
            SaveCommand.NotifyCanExecuteChanged();
            Exporter.PrepareForDocument(DocumentFolder, FileName);
        }
        return true;
    }

    /// <summary>Guarda si hay cambios (solo por acción del usuario). Devuelve false si falló la escritura.</summary>
    bool TrySave(FsNode node)
    {
        if (!node.IsDirty || (node.Content is null && ReadEditorText?.Invoke(node) is null)) return true;
        var text = SyncAndGetContent(node);
        try
        {
            File.WriteAllText(node.FullPath, text);
            UpdateFileStamp(node, node.FullPath);
            node.IsDirty = false;
            if (node == _active)
            {
                _conflictNotifiedUtc = null;
                _conflictNotifiedLength = -1;
                IsDirty = false;
            }
            Error = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = "No se pudo guardar: " + e.Message;
            return false;
        }
    }

    static void UpdateFileStamp(FsNode node, string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists)
            {
                node.LastWriteUtc = info.LastWriteTimeUtc;
                node.FileLength = info.Length;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // No es crítico si falla la lectura de metadatos tras guardar
        }
    }

    // NoInlining evita cargar System.IO.FileSystem.Watcher en el arranque hasta abrir un archivo en disco
    [MethodImpl(MethodImplOptions.NoInlining)]
    void UpdateActiveFileWatch(FsNode? node)
    {
        CancelCurrentExternalReload();
        _conflictNotifiedUtc = null;
        _conflictNotifiedLength = -1;

        if (node is null || node.IsUntitled)
        {
            _fileWatcher?.Watch(null);
            return;
        }

        _fileWatcher ??= new ActiveFileWatcher(() => ExternalReloadDebounceDelay, OnActiveFileExternallyChanged);
        _fileWatcher.Watch(node.FullPath);
    }

    void CancelCurrentExternalReload()
    {
        var prev = Interlocked.Exchange(ref _externalReloadCts, null);
        if (prev is null) return;
        try { prev.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    void OnActiveFileExternallyChanged(string changedPath)
    {
        var node = _active;
        if (node is null || node.IsUntitled || !SameNormalizedPath(node.FullPath, changedPath)) return;

        var cts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _externalReloadCts, cts);
        if (prev is not null)
        {
            try { prev.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        _ = ProcessExternalChangeAsync(node, changedPath, cts);
    }

    async Task ProcessExternalChangeAsync(FsNode node, string changedPath, CancellationTokenSource cts)
    {
        using var _ = cts;
        var ct = cts.Token;

        try
        {
            var info = new FileInfo(changedPath);
            if (!info.Exists) return;

            var lastWrite = info.LastWriteTimeUtc;
            var length = info.Length;
            if (node.LastWriteUtc == lastWrite && node.FileLength == length) return;

            if (node.IsDirty)
            {
                if (!ct.IsCancellationRequested)
                    RunOnUi(() => NotifyExternalConflict(node, changedPath, lastWrite, length));
                return;
            }

            var read = await TryReadFileWithRetryAsync(changedPath, ct).ConfigureAwait(false);
            if (read is null || ct.IsCancellationRequested) return;

            var (text, finalWrite, finalLength) = read.Value;
            RunOnUi(() => ApplyExternalReload(node, changedPath, text, finalWrite, finalLength));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    static async Task<(string Text, DateTime LastWriteUtc, long Length)?> TryReadFileWithRetryAsync(
        string path, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(path)) return null;

            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(fs, detectEncodingFromByteOrderMarks: true);
                var text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                var info = new FileInfo(path);
                return (text, info.Exists ? info.LastWriteTimeUtc : DateTime.UtcNow, info.Exists ? info.Length : text.Length);
            }
            catch (IOException) when (attempt < 2)
            {
                await Task.Delay(60, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        return null;
    }

    void RunOnUi(Action action)
    {
        if (DispatchToUi is { } dispatch) dispatch(action);
        else action();
    }

    void NotifyExternalConflict(FsNode node, string changedPath, DateTime lastWrite, long length)
    {
        if (node != _active || node.IsUntitled || !SameNormalizedPath(node.FullPath, changedPath) || !node.IsDirty) return;
        if (_conflictNotifiedUtc == lastWrite && _conflictNotifiedLength == length) return;

        _conflictNotifiedUtc = lastWrite;
        _conflictNotifiedLength = length;
        Error = "El archivo cambió en disco. Guarda o cierra sin guardar para ver los cambios externos.";
    }

    void ApplyExternalReload(FsNode node, string changedPath, string text, DateTime lastWrite, long length)
    {
        if (node != _active || node.IsUntitled || !SameNormalizedPath(node.FullPath, changedPath)) return;
        if (node.IsDirty)
        {
            NotifyExternalConflict(node, changedPath, lastWrite, length);
            return;
        }

        node.LastWriteUtc = lastWrite;
        node.FileLength = length;
        if (string.Equals(node.Content, text, StringComparison.Ordinal)) return;

        node.Content = text;
        node.HtmlCheckedContent = null;
        ExternalContentReloaded?.Invoke(node, text);
        Markdown = text;
    }

    public void Dispose()
    {
        _fileWatcher?.Dispose();
        _fileWatcher = null;

        _errorTimerCts?.Cancel();
        _errorTimerCts?.Dispose();
        _errorTimerCts = null;

        CancelCurrentExternalReload();
    }
}
