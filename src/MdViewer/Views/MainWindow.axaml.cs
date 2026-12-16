using System;
using System.Collections.Generic;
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

    static readonly string[] ConvertibleExtensions =
    [
        ".pdf",
        ".doc", ".docx", ".rtf", ".odt",
        ".ppt", ".pptx", ".pps", ".ppsx", ".odp",
        ".xls", ".xlsx", ".xlsm", ".csv", ".ods",
        ".html", ".htm", ".json", ".xml",
    ];

    bool? _narrow;
    bool _closeConfirmed;
    bool _filesMinHeightPending;

    // Hosts creados bajo demanda: mantener solo interfaces aquí evita que el CLR cargue
    // Markdown.Avalonia, AvaloniaEdit, TextMateSharp y NativeWebView durante el arranque.
    INativeMarkdownHost? _nativeViewer;
    IMarkdownEditorHost? _editor;
    IWebMarkdownHost? _webViewer;
    Control? _converterPanel;

    string? _webRendered; // Markdown que tiene cargado el visor web

    public MainWindow()
    {
        InitializeComponent();

        ActualThemeVariantChanged += (_, _) => OnThemeChanged();
        ApplyExplorerLayout();
        ShowWidth();

        // Ctrl+O / Ctrl+N / Ctrl+I: atajos de abrir, crear y convertir
        KeyBindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.O, KeyModifiers.Control),
            Command = new RelayCommand(() => AddFile(null, new RoutedEventArgs())),
        });
        KeyBindings.Add(new KeyBinding
        {
            Gesture = new KeyGesture(Key.N, KeyModifiers.Control),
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
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Vm.IsConverterOpen && !Vm.Converter.IsConverting)
            {
                Vm.IsConverterOpen = false;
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

        Split.PropertyChanged += (_, e) =>
        {
            if (e.Property == SplitView.IsPaneOpenProperty || e.Property == SplitView.DisplayModeProperty)
                UpdateWebViewer();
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
        _nativeViewer = new NativeMarkdownHost(() => Clipboard, () => WidthSlider.Value);
        ViewerHost.Children.Add(_nativeViewer.Control);
        return _nativeViewer;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    IMarkdownEditorHost EnsureEditor()
    {
        if (_editor is not null) return _editor;
        _editor = new MarkdownEditorHost(IsDark);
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
        if (vm.IsConverterOpen) EnsureConverterPanel();
    }

    void UpdateNativeViewer()
    {
        if (DataContext is not MainViewModel vm) return;
        if (vm.ShowNativeViewer)
        {
            var viewer = EnsureNativeViewer();
            viewer.SetContent(vm.NativeMarkdown, vm.DocumentFolder);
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
            editor.ShowNode(vm.ActiveNode, vm.NotifyNodeEdited);
            editor.IsVisible = true;
        }
        else if (_editor is not null)
        {
            _editor.IsVisible = false;
        }
    }

    // Muestra el visor web cuando el documento tiene HTML y lo carga si cambió. Es una ventana nativa del sistema
    // (se dibuja encima de todo), así que se oculta mientras el explorador se superpone en ventanas angostas.
    [MethodImpl(MethodImplOptions.NoInlining)]
    void UpdateWebViewer()
    {
        if (DataContext is not MainViewModel vm) return;
        var show = vm.ShowWebViewer && !(Split.DisplayMode == SplitViewDisplayMode.Overlay && Split.IsPaneOpen);
        if (show && !ReferenceEquals(_webRendered, vm.Markdown))
        {
            try
            {
                _webRendered = vm.Markdown;
                var web = EnsureWebViewer();
                web.Navigate(MarkdownHtml.WritePage(vm.Markdown, vm.DocumentFolder, IsDark, Math.Round(WidthSlider.Value / 2) * 2));
            }
            catch (Exception)
            {
                // Sin navegador del sistema (p. ej. Linux sin WebKitGTK): los documentos con HTML van al visor nativo
                vm.WebViewerUnavailable = true;
                show = false;
            }
        }
        if (_webViewer is not null) _webViewer.IsVisible = show;
    }

    // Enlaces del visor web: anclas en la misma página, otros .md en la app, el resto en la app del sistema
    async void OpenLink(Uri uri)
    {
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
    }

    void ToggleTheme(object? sender, RoutedEventArgs e) =>
        Application.Current!.RequestedThemeVariant =
            ActualThemeVariant == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;

    void TogglePane(object? sender, RoutedEventArgs e) => Split.IsPaneOpen = !Split.IsPaneOpen;

    async void ShowAbout(object? sender, RoutedEventArgs e) => await new AboutWindow().ShowDialog(this);

    async void CopyMarkdownClick(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null || string.IsNullOrEmpty(Vm.Markdown)) return;
        await Clipboard.SetTextAsync(Vm.Markdown);
    }

    void MainDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    void MainDrop(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File)) return;
        var items = e.DataTransfer.TryGetFiles();
        if (items is null) return;

        var mdFiles = new List<string>();
        var convertible = new List<string>();

        foreach (var path in items.Select(f => f.TryGetLocalPath()).OfType<string>())
        {
            var ext = IOPath.GetExtension(path);
            if (Directory.Exists(path) || Array.Exists(ConvertibleExtensions, x => string.Equals(x, ext, StringComparison.OrdinalIgnoreCase)))
            {
                convertible.Add(path);
            }
            else if (ext.Equals(".md", StringComparison.OrdinalIgnoreCase))
            {
                mdFiles.Add(path);
            }
        }

        if (mdFiles.Count > 0)
        {
            Vm.OpenFiles(mdFiles);
        }

        if (convertible.Count > 0)
        {
            Vm.Converter.AddPaths(convertible);
            Vm.IsConverterOpen = true;
        }
    }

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
        Dispatcher.UIThread.Post(() => _editor?.Focus(), DispatcherPriority.Loaded);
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
        var rows = FilesTree.GetRealizedContainers().ToList();
        var content = FilesHint.IsVisible
            ? FilesHint.Bounds.Height + FilesHint.Margin.Top + FilesHint.Margin.Bottom
            : rows.Count == 0 ? 0 : rows.Average(r => r.Bounds.Height) * FilesTree.ItemCount + FilesTree.Padding.Top + FilesTree.Padding.Bottom;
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
        if (!node.IsFolder)
        {
            if (Vm.IsConverterOpen) Vm.IsConverterOpen = false;
            return;
        }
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

    // Barra inferior: ancho máximo del texto en el visor
    void ViewerWidthChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        ShowWidth();
        _nativeViewer?.ApplyWidth(e.NewValue);
        if (_webViewer?.IsVisible == true) _webViewer.SetWidth(e.NewValue);
        else _webRendered = null; // se vuelve a generar con el ancho nuevo la próxima vez que se muestre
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
        if (DataContext is not MainViewModel vm) return;
        vm.ConfirmUnsaved = AskUnsavedAsync;
        vm.AskSavePath = AskSavePathAsync;
        vm.ExternalContentReloaded = (node, text) => _editor?.SyncExternalText(node, text);
        vm.Files.CollectionChanged += (_, _) => QueueFilesMinHeight();
        QueueFilesMinHeight();
        vm.PropertyChanged += (_, p) =>
        {
            switch (p.PropertyName)
            {
                case nameof(MainViewModel.IsConverterOpen):
                    UpdateConverterPanel();
                    break;
                case nameof(MainViewModel.ShowNativeViewer):
                case nameof(MainViewModel.NativeMarkdown):
                case nameof(MainViewModel.DocumentFolder):
                    UpdateNativeViewer();
                    break;
                case nameof(MainViewModel.ShowEditor):
                case nameof(MainViewModel.ActiveNode):
                    UpdateEditor();
                    break;
                case nameof(MainViewModel.ShowWebViewer):
                case nameof(MainViewModel.Markdown):
                    UpdateWebViewer();
                    break;
            }
        };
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
