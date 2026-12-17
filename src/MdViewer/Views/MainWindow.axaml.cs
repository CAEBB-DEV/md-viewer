using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using IOPath = System.IO.Path;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MdViewer.ViewModels;

namespace MdViewer.Views;

public partial class MainWindow : Window
{
    const double NarrowWidth = 760;
    static readonly KeyGesture OpenFileGesture = new(Key.O, KeyModifiers.Control);
    static readonly KeyGesture NewFileGesture = new(Key.N, KeyModifiers.Control);

    bool? _narrow;
    bool _closeConfirmed;
    bool _filesMinHeightPending;
    bool _contentUpdatePending;
    bool _widthUpdatePending;
    int _webRenderVersion;
    MainViewModel? _subscribedVm;

    // Hosts creados bajo demanda: mantener solo interfaces aquí evita que el CLR cargue
    // Markdown.Avalonia, AvaloniaEdit, TextMateSharp y NativeWebView durante el arranque.
    INativeMarkdownHost? _nativeViewer;
    IMarkdownEditorHost? _editor;
    IWebMarkdownHost? _webViewer;
    Control? _converterPanel;
    Control? _exportPanel;

    string? _webRendered; // Markdown que tiene cargado el visor web

    public MainWindow()
    {
        InitializeComponent();

        ActualThemeVariantChanged += (_, _) => OnThemeChanged();
        Opened += (_, _) => UpdateChromeMetrics();
        ApplyExplorerLayout();
        ShowWidth();
        UpdateChromeMetrics();

        // Ctrl+O / Ctrl+N / Ctrl+I: atajos de abrir, crear y convertir
        KeyBindings.Add(new KeyBinding
        {
            Gesture = OpenFileGesture,
            Command = new RelayCommand(() => AddFile(null, new RoutedEventArgs())),
        });
        KeyBindings.Add(new KeyBinding
        {
            Gesture = NewFileGesture,
            Command = new RelayCommand(() => CreateFile(null, new RoutedEventArgs())),
        });
        KeyBindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.I, KeyModifiers.Control),
            Command = new RelayCommand(() =>
            {
                if (!Vm.Converter.IsConverting) Vm.IsConverterOpen = !Vm.IsConverterOpen;
            }),
        });
        KeyBindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.E, KeyModifiers.Control),
            Command = new RelayCommand(() =>
            {
                if (Vm.HasDocument && !Vm.Exporter.IsExporting) Vm.IsExportOpen = !Vm.IsExportOpen;
            }),
        });
        KeyBindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.G, KeyModifiers.Control),
            Command = new RelayCommand(() =>
            {
                if (Vm.ShowEditor) OpenGoToLine();
            }),
        });
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (GoToLineBox.IsVisible)
            {
                CloseGoToLine(refocusEditor: true);
                e.Handled = true;
            }
            else if (Vm.IsConverterOpen && !Vm.Converter.IsConverting)
            {
                Vm.IsConverterOpen = false;
                e.Handled = true;
            }
            else if (Vm.IsExportOpen && !Vm.Exporter.IsExporting)
            {
                Vm.IsExportOpen = false;
                e.Handled = true;
            }
        };

        AddHandler(DragDrop.DragOverEvent, MainDragOver);
        AddHandler(DragDrop.DropEvent, MainDrop);

        foreach (var tree in new[] { FilesTree, FoldersTree })
        {
            tree.AddHandler(TappedEvent, ExplorerTapped);
            tree.AddHandler(DoubleTappedEvent, ExplorerDoubleTapped, handledEventsToo: true); // aunque el TreeViewItem lo marque
        }
        AttachExplorerContextMenu(FilesTree, isFilesTree: true);
        AttachExplorerContextMenu(FoldersTree, isFilesTree: false);

        Split.PropertyChanged += (_, e) =>
        {
            if (e.Property == SplitView.IsPaneOpenProperty || e.Property == SplitView.DisplayModeProperty)
                ScheduleContentUpdate();
        };
    }

    MainViewModel Vm => (MainViewModel)DataContext!;

    bool IsDark => ActualThemeVariant == ThemeVariant.Dark;

    void OnThemeChanged()
    {
        _editor?.ApplyTheme(IsDark);
        if (_webViewer?.IsVisible == true) _webViewer.SetTheme(IsDark);
        else _webRendered = null;
    }

    // ---------- Hosts bajo demanda (NoInlining impide que el JIT cargue los ensamblados en el ctor de MainWindow) ----------

    [MethodImpl(MethodImplOptions.NoInlining)]
    INativeMarkdownHost EnsureNativeViewer()
    {
        if (_nativeViewer is not null) return _nativeViewer;
        var actions = new ViewerContextActions(
            GetClipboard: () => Clipboard,
            GetWidth: () => WidthSlider.Value,
            CopyAllMarkdown: CopyActiveMarkdownAsync,
            EditDocument: () => { if (Vm.HasDocument) Vm.IsEditing = true; },
            ExportDocument: () => { if (Vm.HasDocument && !Vm.Exporter.IsExporting) Vm.IsExportOpen = true; },
            CanRevealInExplorer: () => Vm.CanRevealActive,
            RevealInExplorer: () => RevealPathInExplorer(Vm.ActiveNode?.FullPath));
        _nativeViewer = new NativeMarkdownHost(actions);
        ViewerHost.Children.Add(_nativeViewer.Control);
        return _nativeViewer;
    }

    internal void WarmUpNativeViewer()
    {
        if (_nativeViewer is null && DataContext is MainViewModel { HasDocument: false })
        {
            EnsureNativeViewer();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    IMarkdownEditorHost EnsureEditor()
    {
        if (_editor is not null) return _editor;
        var actions = new EditorContextActions(
            OnStatusChanged: status => Vm.UpdateEditorStatus(status),
            CopyAllMarkdown: CopyActiveMarkdownAsync,
            OpenGoToLine: OpenGoToLine,
            ExitEditMode: () => { if (Vm.HasDocument) Vm.IsEditing = false; },
            CanSave: () => Vm.CanSave,
            SaveDocument: () => { if (Vm.SaveCommand.CanExecute(null)) Vm.SaveCommand.Execute(null); },
            CanRevealInExplorer: () => Vm.CanRevealActive,
            RevealInExplorer: () => RevealPathInExplorer(Vm.ActiveNode?.FullPath));
        _editor = new MarkdownEditorHost(IsDark, actions);
        EditorHost.Children.Add(_editor.Control);
        return _editor;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    IWebMarkdownHost EnsureWebViewer()
    {
        if (_webViewer is not null) return _webViewer;
        _webViewer = new WebMarkdownHost(this, OpenLink);
        WebHost.Children.Add(_webViewer.Control);
        return _webViewer;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void EnsureConverterPanel()
    {
        if (_converterPanel is not null) return;
        _converterPanel = new ConverterPanel();
        ConverterHost.Children.Add(_converterPanel);
    }

    void UpdateConverterPanel()
    {
        if (DataContext is not MainViewModel vm) return;
        if (vm.IsConverterOpen)
        {
            EnsureConverterPanel();
            ConverterHost.IsVisible = true;
            ExportHost.IsVisible = false;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void EnsureExportPanel()
    {
        if (_exportPanel is not null) return;
        _exportPanel = new ExportPanel();
        ExportHost.Children.Add(_exportPanel);
    }

    void UpdateExportPanel()
    {
        if (DataContext is not MainViewModel vm) return;
        if (vm.IsExportOpen)
        {
            EnsureExportPanel();
            ExportHost.IsVisible = true;
            ConverterHost.IsVisible = false;
        }
    }

    // Coalesce múltiples PropertyChanged durante Activate() en una sola actualización del visor/editor
    void ScheduleContentUpdate()
    {
        if (_contentUpdatePending) return;
        _contentUpdatePending = true;
        Dispatcher.UIThread.Post(FlushContentUpdate, DispatcherPriority.Background);
    }

    void FlushContentUpdate()
    {
        _contentUpdatePending = false;
        UpdateNativeViewer();
        UpdateEditor();
        UpdateWebViewer();
    }

    void UpdateNativeViewer()
    {
        if (DataContext is not MainViewModel vm) return;
        if (vm.ShowNativeViewer)
        {
            var viewer = EnsureNativeViewer();
            viewer.SetContent(vm.NativeMarkdown, vm.DocumentFolder, vm.ActiveNode);
            viewer.IsVisible = true;
        }
        else if (_nativeViewer is not null)
        {
            _nativeViewer.IsVisible = false;
        }
    }

    void UpdateEditor()
    {
        if (DataContext is not MainViewModel vm) return;
        if (vm.ShowEditor)
        {
            var editor = EnsureEditor();
            editor.ShowNode(vm.ActiveNode, vm.MarkNodeDirty);
            editor.IsVisible = true;
        }
        else
        {
            if (GoToLineBox.IsVisible)
            {
                CloseGoToLine(refocusEditor: false);
            }
            if (_editor is not null)
            {
                _editor.IsVisible = false;
                if (vm.ActiveNode is null)
                {
                    _editor.ShowNode(null, vm.MarkNodeDirty);
                }
            }
        }
    }

    // Muestra el visor web cuando el documento tiene HTML y lo carga si cambió. Es una ventana nativa del sistema
    // (se dibuja encima de todo), así que se oculta mientras el explorador se superpone en ventanas angostas.
    [MethodImpl(MethodImplOptions.NoInlining)]
    async void UpdateWebViewer()
    {
        if (DataContext is not MainViewModel vm) return;
        var version = ++_webRenderVersion;
        var show = vm.ShowWebViewer && !(Split.DisplayMode == SplitViewDisplayMode.Overlay && Split.IsPaneOpen);
        if (show && !ReferenceEquals(_webRendered, vm.Markdown))
        {
            var markdown = vm.Markdown;
            var folder = vm.DocumentFolder;
            var dark = IsDark;
            var width = Math.Round(WidthSlider.Value / 2) * 2;
            var canSave = vm.CanSave;
            var canReveal = vm.CanRevealActive;
            try
            {
                var uri = await Task.Run(() => MarkdownHtml.WritePage(markdown, folder, dark, width, canSave, canReveal));
                if (version != _webRenderVersion) return;
                if (!vm.ShowWebViewer || (Split.DisplayMode == SplitViewDisplayMode.Overlay && Split.IsPaneOpen)) return;

                _webRendered = markdown;
                var web = EnsureWebViewer();
                web.Navigate(uri);
                web.IsVisible = true;
                return;
            }
            catch (Exception)
            {
                if (version != _webRenderVersion) return;
                // Sin navegador del sistema (p. ej. Linux sin WebKitGTK): los documentos con HTML van al visor nativo
                vm.WebViewerUnavailable = true;
                show = false;
            }
        }
        if (_webViewer is not null)
        {
            _webViewer.IsVisible = show;
            if (show)
            {
                _webViewer.SetCanSave(vm.CanSave);
                _webViewer.SetCanReveal(vm.CanRevealActive);
            }
        }
    }

    // Enlaces del visor web: acciones flotantes del documento, anclas en la página, otros .md en la app o enlaces externos
    async void OpenLink(Uri uri)
    {
        if (uri.Scheme.Equals("mdviewer", StringComparison.OrdinalIgnoreCase))
        {
            switch (uri.Host.ToLowerInvariant())
            {
                case "edit":
                    Vm.IsEditing = true;
                    break;
                case "save":
                    if (Vm.SaveCommand.CanExecute(null)) Vm.SaveCommand.Execute(null);
                    break;
                case "close":
                    if (Vm.CloseViewCommand.CanExecute(null)) Vm.CloseViewCommand.Execute(null);
                    break;
                case "copy-md":
                    await CopyActiveMarkdownAsync();
                    break;
                case "export":
                    if (Vm.HasDocument && !Vm.Exporter.IsExporting) Vm.IsExportOpen = true;
                    break;
                case "reveal":
                    RevealPathInExplorer(Vm.ActiveNode?.FullPath);
                    break;
            }
            return;
        }

        if (uri.Fragment.Length > 1 && (!uri.IsFile || Directory.Exists(uri.LocalPath)))
        {
            if (_webViewer is not null) await _webViewer.ScrollToAnchorAsync(uri.Fragment[1..]);
        }
        else if (uri.IsFile && IOPath.GetExtension(uri.LocalPath).Equals(".md", StringComparison.OrdinalIgnoreCase))
            Vm.OpenExternal(uri.LocalPath);
        else
            await Launcher.LaunchUriAsync(uri);
    }

    WindowState _restoreState = WindowState.Maximized;

    /// <summary>Restaura la ventana si estaba minimizada (al estado que tenía) y la pone al frente.</summary>
    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = _restoreState;
        Activate();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && change.GetNewValue<WindowState>() is var state and not WindowState.Minimized)
            _restoreState = state;

        if (change.Property == OffScreenMarginProperty
            || change.Property == WindowDecorationMarginProperty
            || change.Property == IsExtendedIntoWindowDecorationsProperty
            || change.Property == WindowStateProperty)
        {
            UpdateChromeMetrics();
        }
    }

    internal static (double LeftInset, double RightInset, bool ShowSeparator) ComputeTitleBarLayout(
        bool isExtended,
        bool isMacOs,
        bool isFullScreen,
        Thickness decorationMargin,
        double captionButtonWidth)
    {
        if (!isExtended) return (0, 0, false);

        if (isMacOs)
        {
            var left = isFullScreen ? 0 : Math.Max(decorationMargin.Left, 78);
            return (left, 0, false);
        }

        var right = Math.Max(decorationMargin.Right, captionButtonWidth * 3);
        return (0, right, true);
    }

    void UpdateChromeMetrics()
    {
        if (RootDock is null) return;

        RootDock.Margin = OffScreenMargin;

        var buttonWidth = this.TryFindResource("CaptionButtonWidth", ActualThemeVariant, out var res) && res is double w && w > 0
            ? w
            : 45.0;

        var (leftInset, rightInset, showSeparator) = ComputeTitleBarLayout(
            IsExtendedIntoWindowDecorations,
            OperatingSystem.IsMacOS(),
            WindowState == WindowState.FullScreen,
            WindowDecorationMargin,
            buttonWidth);

        CaptionButtonsSpacer.Width = rightInset;
        CaptionSeparator.IsVisible = showSeparator;
        TitleBarGrid.Margin = new Thickness(leftInset, 0, showSeparator ? 0 : 8, 0);
        TitleBarBorder.Height = IsExtendedIntoWindowDecorations && WindowDecorationMargin.Top > 44
            ? WindowDecorationMargin.Top
            : 44;
    }

    void ToggleTheme(object? sender, RoutedEventArgs e) =>
        Application.Current!.RequestedThemeVariant =
            ActualThemeVariant == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;

    void TogglePane(object? sender, RoutedEventArgs e) => Split.IsPaneOpen = !Split.IsPaneOpen;

    async void ShowAbout(object? sender, RoutedEventArgs e) => await new AboutWindow().ShowDialog(this);

    Task CopyActiveMarkdownAsync() => CopyTextAsync(Vm.GetActiveContent());

    async Task CopyNodeMarkdownAsync(FsNode node)
    {
        if (Vm.GetNodeContentForCopy(node) is { } text)
            await CopyTextAsync(text);
    }

    async Task CopyTextAsync(string? text)
    {
        if (Clipboard is null || string.IsNullOrEmpty(text)) return;
        await Clipboard.SetTextAsync(text);
    }

    void RevealPathInExplorer(string? path)
    {
        if (!FileSystemHelper.RevealInFileManager(path))
            Vm.Error = "No se pudo abrir la ubicación en el explorador de archivos.";
    }

    void AttachExplorerContextMenu(TreeView tree, bool isFilesTree)
    {
        FsNode? contextNode = null;
        tree.AddHandler(Control.ContextRequestedEvent, (_, e) =>
        {
            contextNode = (e.Source as Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as FsNode;
        }, RoutingStrategies.Tunnel);

        var menu = new ContextMenu();
        menu.Opening += (_, _) => PopulateExplorerContextMenu(menu, contextNode, isFilesTree);
        menu.Closing += (_, _) => contextNode = null;
        tree.ContextMenu = menu;
    }

    void PopulateExplorerContextMenu(ContextMenu menu, FsNode? node, bool isFilesTree)
    {
        menu.Items.Clear();

        static MenuItem MakeItem(string header, Action onClick, KeyGesture? gesture = null, bool enabled = true)
        {
            var item = new MenuItem { Header = header, InputGesture = gesture, IsEnabled = enabled };
            item.Click += (_, _) => onClick();
            return item;
        }

        if (node is null)
        {
            if (isFilesTree)
            {
                menu.Items.Add(MakeItem("Nuevo archivo", () => CreateFile(null, new RoutedEventArgs()), NewFileGesture));
                menu.Items.Add(MakeItem("Abrir archivos...", () => AddFile(null, new RoutedEventArgs()), OpenFileGesture));
            }
            else
            {
                menu.Items.Add(MakeItem("Agregar carpeta...", () => AddFolder(null, new RoutedEventArgs())));
            }
            return;
        }

        if (node.IsFolder)
        {
            menu.Items.Add(MakeItem(node.IsExpanded ? "Contraer" : "Expandir", () => node.IsExpanded = !node.IsExpanded));
            menu.Items.Add(new Separator());
            menu.Items.Add(MakeItem("Mostrar en el explorador de archivos", () => RevealPathInExplorer(node.FullPath)));
            menu.Items.Add(MakeItem("Copiar ruta", () => _ = CopyTextAsync(node.FullPath)));
            if (node.IsRoot)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(MakeItem("Quitar carpeta", () => Vm.CloseItemCommand.Execute(node)));
            }
            return;
        }

        var inOpenFiles = isFilesTree || Vm.Files.Contains(node);
        menu.Items.Add(MakeItem(
            inOpenFiles ? "Abrir" : "Mantener en Archivos",
            () =>
            {
                if (inOpenFiles) Vm.SelectedFile = node;
                else Vm.KeepOpen(node);
            }));
        menu.Items.Add(MakeItem("Editar", () => Vm.OpenAndEdit(node)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MakeItem("Mostrar en el explorador de archivos", () => RevealPathInExplorer(node.FullPath), enabled: !node.IsUntitled));
        menu.Items.Add(MakeItem("Copiar ruta", () => _ = CopyTextAsync(node.FullPath), enabled: !node.IsUntitled));
        menu.Items.Add(MakeItem("Copiar contenido Markdown", () => _ = CopyNodeMarkdownAsync(node)));

        if (node.IsDirty || node.IsUntitled || node.IsRoot)
        {
            menu.Items.Add(new Separator());
            if (node.IsDirty || node.IsUntitled)
                menu.Items.Add(MakeItem("Guardar", () => _ = Vm.SaveNodeAsync(node)));
            if (node.IsRoot)
                menu.Items.Add(MakeItem("Cerrar", () => Vm.CloseItemCommand.Execute(node)));
        }
    }

    void OpenGoToLineClick(object? sender, RoutedEventArgs e)
    {
        if (GoToLineBox.IsVisible) CloseGoToLine(refocusEditor: true);
        else OpenGoToLine();
    }

    void OpenGoToLine()
    {
        if (!Vm.ShowEditor) return;
        GoToLineBox.Text = string.Empty;
        ToolTip.SetTip(GoToLineBox, $"Escribe una línea entre 1 y {Vm.EditorStatus.LineCount:N0} (ej. 42 o 42:10) y presiona Enter");
        GoToLineBox.IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            GoToLineBox.Focus();
            GoToLineBox.SelectAll();
        }, DispatcherPriority.Input);
    }

    void CloseGoToLine(bool refocusEditor)
    {
        if (!GoToLineBox.IsVisible) return;
        GoToLineBox.IsVisible = false;
        GoToLineBox.Text = string.Empty;
        if (refocusEditor && Vm.ShowEditor)
            _editor?.Focus();
    }

    void GoToLineBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            if (MainViewModel.TryParseGoToLine(GoToLineBox.Text, Vm.EditorStatus.LineCount, out var line, out var col))
            {
                CloseGoToLine(refocusEditor: false);
                _editor?.GoToLine(line, col);
            }
            else
            {
                Vm.Error = $"Ingresa una línea entre 1 y {Vm.EditorStatus.LineCount:N0} (ej. 42 o 42:10).";
                GoToLineBox.SelectAll();
            }
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseGoToLine(refocusEditor: true);
        }
    }

    void GoToLineBoxLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (GoToLineStatusButton.IsPointerOver) return;
        CloseGoToLine(refocusEditor: false);
    }

    void MainDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    async void MainDrop(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File)) return;
        var items = e.DataTransfer.TryGetFiles();
        if (items is null) return;

        var mdFiles = new List<string>();
        var convertible = new List<string>();

        foreach (var path in items.Select(f => f.TryGetLocalPath()).OfType<string>())
        {
            var ext = IOPath.GetExtension(path);
            if (ext.Equals(".md", StringComparison.OrdinalIgnoreCase))
            {
                mdFiles.Add(path);
            }
            else if (Directory.Exists(path) || IsConvertibleDrop(path))
            {
                convertible.Add(path);
            }
        }

        if (mdFiles.Count > 0)
        {
            Vm.OpenFiles(mdFiles);
        }

        if (convertible.Count > 0)
        {
            Vm.IsConverterOpen = true;
            await Vm.Converter.AddPathsAsync(convertible);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsConvertibleDrop(string path) => MdViewer.Conversion.DocumentConverterService.IsSupported(path);

    async void AddFolder(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = "Agregar carpetas", AllowMultiple = true });
        Vm.AddFolders(folders.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    // Crear: documento nuevo sin título, directo en el editor (la ubicación se pide al guardarlo)
    void CreateFile(object? sender, RoutedEventArgs e)
    {
        Vm.NewDocument();
        Dispatcher.UIThread.Post(() => _editor?.Focus(), DispatcherPriority.Background);
    }

    // Guardar un documento nuevo: el diálogo de guardar elige carpeta y nombre (.md)
    async Task<string?> AskSavePathAsync(string suggestedName)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Guardar archivo Markdown",
            SuggestedFileName = suggestedName,
            DefaultExtension = "md",
            FileTypeChoices = [new FilePickerFileType("Markdown") { Patterns = ["*.md"] }],
            ShowOverwritePrompt = true,
        });
        return file?.TryGetLocalPath();
    }

    async void AddFile(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Abrir archivos Markdown",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Markdown") { Patterns = ["*.md"] }],
        });
        Vm.OpenFiles(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    // Arrastrar el borde derecho del explorador cambia su ancho
    void ResizePane(object? sender, VectorEventArgs e) =>
        Split.OpenPaneLength = Math.Clamp(Split.OpenPaneLength + e.Vector.X, 160, Math.Max(160, Bounds.Width - 300));

    // ---------- Paneles Archivos / Carpetas: alto con el separador y botón ▾ para plegar Carpetas ----------
    // Archivos no se pliega y nunca baja de la mitad del alto; Carpetas se puede plegar hasta su encabezado.

    const double PanelMinHeight = 90;
    GridLength _filesHeight = new(1, GridUnitType.Star), _foldersHeight = new(1, GridUnitType.Star);

    // Clic en cualquier parte del encabezado (flecha, título o espacio vacío), salvo en el botón +
    void FoldersHeaderTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
        // Recuerda el alto actual de los paneles (incluido lo ajustado con el separador)
        if (FoldersBody.IsVisible)
        {
            _filesHeight = ExplorerGrid.RowDefinitions[0].Height;
            _foldersHeight = ExplorerGrid.RowDefinitions[2].Height;
        }
        FoldersBody.IsVisible = !FoldersBody.IsVisible;
        ApplyExplorerLayout();
    }

    // Carpetas abierto: cada panel ocupa su alto (proporcional). Plegado: solo su encabezado, sin separador.
    void ApplyExplorerLayout()
    {
        var rows = ExplorerGrid.RowDefinitions;
        var foldersOpen = FoldersBody.IsVisible;
        rows[0].Height = foldersOpen ? _filesHeight : new GridLength(1, GridUnitType.Star);
        rows[2].Height = foldersOpen ? _foldersHeight : GridLength.Auto;
        rows[2].MinHeight = foldersOpen ? PanelMinHeight : 0;
        ExplorerSplitter.IsVisible = foldersOpen;
        FoldersToggle.Classes.Set("collapsed", !foldersOpen);
        QueueFilesMinHeight();
    }

    // Recalcula el alto mínimo de Archivos después del layout (coalescido para evitar pasadas repetidas al iniciar)
    void QueueFilesMinHeight()
    {
        if (_filesMinHeightPending) return;
        _filesMinHeightPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _filesMinHeightPending = false;
            UpdateFilesMinHeight();
        }, DispatcherPriority.Background);
    }

    // Archivos nunca tapa un archivo abierto: su alto mínimo es el que necesita para mostrarlos todos (crece al abrir
    // más y el separador no lo deja bajar de ahí). Tope: Carpetas conserva su mínimo; si no caben, Archivos se desplaza.
    void UpdateFilesMinHeight()
    {
        double content;
        if (FilesHint.IsVisible)
        {
            content = FilesHint.Bounds.Height + FilesHint.Margin.Top + FilesHint.Margin.Bottom;
        }
        else
        {
            double heightSum = 0;
            var rowCount = 0;
            foreach (var rowContainer in FilesTree.GetRealizedContainers())
            {
                heightSum += rowContainer.Bounds.Height;
                rowCount++;
            }
            content = rowCount == 0
                ? 0
                : (heightSum / rowCount) * FilesTree.ItemCount + FilesTree.Padding.Top + FilesTree.Padding.Bottom;
        }
        var needed = FilesHeader.Bounds.Bottom + FilesHeader.Margin.Bottom + content + 2; // + borde del panel
        var max = ExplorerGrid.Bounds.Height - ExplorerGrid.RowDefinitions[1].ActualHeight
                  - (FoldersBody.IsVisible ? PanelMinHeight : FoldersBody.FindAncestorOfType<Border>()?.Bounds.Height ?? 0);
        var min = Math.Round(Math.Max(0, Math.Min(needed, max)));
        var row = ExplorerGrid.RowDefinitions[0];
        if (Math.Abs(row.MinHeight - min) > 0.5) row.MinHeight = min;
    }

    // Clic en cualquier parte de la fila de una carpeta (también la sangría y los márgenes, que son del TreeViewItem
    // y no del contenido de la fila): la despliega o la pliega. Se escucha en el árbol para cubrir toda la fila.
    FsNode? _lastTappedFolder;
    bool _lastTappedExpanded;

    // Nodo de la fila donde ocurrió el evento; null sobre un botón (la flecha ▸ y el ✕ hacen lo suyo)
    static FsNode? ExplorerNodeAt(RoutedEventArgs e) =>
        e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is null
            ? source.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext as FsNode
            : null;

    void ExplorerTapped(object? sender, TappedEventArgs e)
    {
        var node = ExplorerNodeAt(e);
        if (node is null) return;
        if (!node.IsFolder) return;
        node.IsExpanded = !node.IsExpanded;
        _lastTappedFolder = node;
        _lastTappedExpanded = node.IsExpanded;
    }

    // Doble clic en un archivo: deja de ser vista previa y pasa a Archivos.
    // En una carpeta, el primer clic ya la desplegó (o plegó) y el TreeViewItem la vuelve a alternar con el doble
    // clic: se deja como quedó tras el primer clic, para que dos clics rápidos no la dejen como estaba.
    void ExplorerDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ExplorerNodeAt(e) is not { } node) return;
        if (!node.IsFolder) Vm.KeepOpen(node);
        else if (node == _lastTappedFolder) node.IsExpanded = _lastTappedExpanded;
        e.Handled = true;
    }

    // En pantallas angostas el explorador se superpone y se cierra al abrir un archivo
    void ExplorerSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_narrow == true && sender is TreeView { SelectedItem: FsNode { IsFolder: false } })
            Split.IsPaneOpen = false;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        QueueFilesMinHeight(); // antes del return: el tope de Archivos depende del alto de la ventana
        var narrow = e.NewSize.Width < NarrowWidth;
        if (narrow == _narrow) return;
        _narrow = narrow;
        Split.DisplayMode = narrow ? SplitViewDisplayMode.Overlay : SplitViewDisplayMode.Inline;
        Split.IsPaneOpen = !narrow;
    }

    // Barra inferior: ancho máximo del texto en el visor (coalescido durante el arrastre para evitar re-layout en cada píxel)
    void ViewerWidthChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        ShowWidth();
        if (_widthUpdatePending) return;
        _widthUpdatePending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _widthUpdatePending = false;
            var width = WidthSlider.Value;
            _nativeViewer?.ApplyWidth(width);
            if (_webViewer?.IsVisible == true) _webViewer.SetWidth(width);
            else _webRendered = null; // se vuelve a generar con el ancho nuevo la próxima vez que se muestre
        }, DispatcherPriority.Background);
    }

    // Cuadro de texto del ancho: muestra el valor del slider; lo escrito se aplica con Enter (dentro de los límites)
    void ShowWidth()
    {
        if (WidthBox is not null && WidthSlider is not null) WidthBox.Text = Math.Round(WidthSlider.Value).ToString();
    }

    void WidthBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (int.TryParse(WidthBox.Text?.Trim(), out var width))
                WidthSlider.Value = Math.Clamp(width, WidthSlider.Minimum, WidthSlider.Maximum);
            ShowWidth(); // también corrige un valor fuera de rango o no numérico
            WidthBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            ShowWidth();
            e.Handled = true;
        }
    }

    // Salir del cuadro sin Enter descarta lo escrito
    void WidthBoxLostFocus(object? sender, FocusChangedEventArgs e) => ShowWidth();

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_subscribedVm is not null)
        {
            _subscribedVm.Files.CollectionChanged -= OnFilesCollectionChanged;
            _subscribedVm.PropertyChanged -= OnVmPropertyChanged;
            _subscribedVm.ReadEditorText = null;
            _subscribedVm.DispatchToUi = null;
            _subscribedVm = null;
        }

        if (DataContext is not MainViewModel vm) return;
        _subscribedVm = vm;
        vm.ConfirmUnsaved = AskUnsavedAsync;
        vm.AskSavePath = AskSavePathAsync;
        vm.ExternalContentReloaded = (node, text) => _editor?.SyncExternalText(node, text);
        vm.ReadEditorText = node => _editor?.GetNodeText(node);
        vm.DispatchToUi = action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background);
        vm.Files.CollectionChanged += OnFilesCollectionChanged;
        QueueFilesMinHeight();
        vm.PropertyChanged += OnVmPropertyChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        _subscribedVm?.Dispose();
    }

    void OnFilesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueFilesMinHeight();

    void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs p)
    {
        switch (p.PropertyName)
        {
            case nameof(MainViewModel.IsConverterOpen):
                UpdateConverterPanel();
                break;
            case nameof(MainViewModel.IsExportOpen):
                UpdateExportPanel();
                break;
            case nameof(MainViewModel.CanSave):
                if (_webViewer?.IsVisible == true) _webViewer.SetCanSave(Vm.CanSave);
                break;
            case nameof(MainViewModel.CanRevealActive):
                if (_webViewer?.IsVisible == true) _webViewer.SetCanReveal(Vm.CanRevealActive);
                break;
            case nameof(MainViewModel.ActiveNode):
                if (GoToLineBox.IsVisible)
                    CloseGoToLine(refocusEditor: false);
                ScheduleContentUpdate();
                break;
            case nameof(MainViewModel.ShowNativeViewer):
            case nameof(MainViewModel.NativeMarkdown):
            case nameof(MainViewModel.DocumentFolder):
            case nameof(MainViewModel.ShowEditor):
            case nameof(MainViewModel.ShowWebViewer):
            case nameof(MainViewModel.Markdown):
                ScheduleContentUpdate();
                break;
        }
    }

    // Al cerrar con cambios pendientes, pregunta; nunca guarda por su cuenta
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || !Vm.HasUnsaved) return;
        e.Cancel = true;
        if (await Vm.ConfirmCloseAllAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }

    /// <summary>Diálogo: Guardar / No guardar / Cancelar. Cerrarlo o pulsar Esc equivale a Cancelar.</summary>
    async Task<UnsavedChoice> AskUnsavedAsync(string fileName)
    {
        var choice = UnsavedChoice.Cancel;
        var dialog = new Window
        {
            Title = "Cambios sin guardar",
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Icon = Icon,
        };
        Button Option(string text, UnsavedChoice value, bool primary = false)
        {
            var button = new Button { Content = text, MinWidth = 110, HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center };
            if (primary) button.Classes.Add("accent");
            button.Click += (_, _) => { choice = value; dialog.Close(); };
            return button;
        }
        dialog.KeyDown += (_, k) => { if (k.Key == Key.Escape) dialog.Close(); };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 20,
            Children =
            {
                new TextBlock
                {
                    Text = $"«{fileName}» tiene cambios sin guardar.\nSi continúas sin guardar, los cambios se perderán.",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                    MaxWidth = 440,
                },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Spacing = 8,
                    Children =
                    {
                        Option("Guardar", UnsavedChoice.Save, primary: true),
                        Option("No guardar", UnsavedChoice.Discard),
                        Option("Cancelar", UnsavedChoice.Cancel),
                    },
                },
            },
        };
        await dialog.ShowDialog(this);
        return choice;
    }
}
