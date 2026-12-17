using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ColorTextBlock.Avalonia;
using Markdown.Avalonia;
using Markdown.Avalonia.SyntaxHigh.StyleCollections;

namespace MdViewer.Views;

internal sealed record ViewerContextActions(
    Func<IClipboard?> GetClipboard,
    Func<double> GetWidth,
    Func<Task> CopyAllMarkdown,
    Action EditDocument,
    Action ExportDocument,
    Func<bool> CanRevealInExplorer,
    Action RevealInExplorer);

internal interface INativeMarkdownHost
{
    Control Control { get; }
    bool IsVisible { get; set; }
    void SetContent(string markdown, string? assetPathRoot, object? documentKey = null);
    void ApplyWidth(double width);
}

/// <summary>
/// Aloja Markdown.Avalonia y AvaloniaEdit (bloques de código) bajo demanda para evitar cargar sus ensamblados
/// al arrancar, y mantiene una caché LRU de visores para cambiar entre archivos recientes sin reconstruir el árbol visual.
/// </summary>
internal sealed class NativeMarkdownHost : INativeMarkdownHost
{
    const double StickyTopMargin = 12;
    const int MaxCachedViewers = 6;

    sealed class ViewerSlot(NativeMarkdownHost host, MarkdownScrollViewer viewer)
    {
        public NativeMarkdownHost Host { get; } = host;
        public MarkdownScrollViewer Viewer { get; } = viewer;
        public string Markdown { get; set; } = string.Empty;
        public string? AssetPathRoot { get; set; }
        public double AppliedWidth { get; set; }
        public StackPanel? DocumentPanel { get; set; }
        public ScrollViewer? ScrollViewer { get; set; }
        public WeakReference<object>? DocumentKey { get; set; }
        public Vector? PendingScrollOffset { get; set; }
        public bool SuppressNextMarkdownEvent { get; set; }
        public HashSet<Button> CopyButtons { get; } = [];
        public long LastUsedTick { get; set; }
    }

    static readonly ConditionalWeakTable<MarkdownScrollViewer, ViewerSlot> Owners = new();
    static Geometry? _copyIcon;

    // Markdown.Avalonia crea por código el botón de copiar en bloques con lenguaje, pero los bloques planos
    // ("```" sin lenguaje) son Border.CodeBlock -> ScrollViewer.CodeBlock -> TextBlock sin botón: los envolvemos igual.
    // LoadedEvent es directo en Avalonia, por eso ambos se capturan con AddClassHandler y se enlazan al visor dueño.
    static NativeMarkdownHost()
    {
        Control.LoadedEvent.AddClassHandler<Button>((button, _) =>
        {
            if (!button.Classes.Contains("CopyButton")) return;

            if (button.Content is not Path)
            {
                var icon = new Path
                {
                    Data = _copyIcon ??= Geometry.Parse(
                        "M5.5,1.5 H13.5 A1,1 0 0 1 14.5,2.5 V10.5 A1,1 0 0 1 13.5,11.5 H5.5 A1,1 0 0 1 4.5,10.5 V2.5 A1,1 0 0 1 5.5,1.5 Z " +
                        "M4.5,4.5 H2.5 A1,1 0 0 0 1.5,5.5 V13.5 A1,1 0 0 0 2.5,14.5 H10.5 A1,1 0 0 0 11.5,13.5 V11.5"),
                    Width = 16,
                    Height = 16,
                    StrokeThickness = 1.4,
                    StrokeLineCap = PenLineCap.Round,
                };
                icon.Bind(Shape.StrokeProperty, button.GetObservable(TemplatedControl.ForegroundProperty));
                button.Content = icon;
                button.Cursor = new Cursor(StandardCursorType.Hand);
                ToolTip.SetTip(button, "Copiar");
            }

            if (button.FindAncestorOfType<MarkdownScrollViewer>() is { } viewer &&
                Owners.TryGetValue(viewer, out var slot))
            {
                slot.Host.AttachCopyButton(slot, button);
            }
        });

        Control.LoadedEvent.AddClassHandler<Border>((border, _) =>
        {
            if (!border.Classes.Contains("CodeBlock") || border.Child is not ScrollViewer) return;

            if (border.FindAncestorOfType<MarkdownScrollViewer>() is { } viewer &&
                Owners.TryGetValue(viewer, out var slot))
            {
                AttachPlainCodeBlockCopyButton(border, slot.Host._actions.GetClipboard);
            }
        });
    }

    internal static bool AttachPlainCodeBlockCopyButton(Border border, Func<IClipboard?> getClipboard)
    {
        if (!border.Classes.Contains("CodeBlock") ||
            border.Child is not ScrollViewer { Content: TextBlock codeText } scrollViewer)
        {
            return false;
        }

        var copyButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
        };
        copyButton.Classes.Add("CopyButton");
        copyButton.Bind(Visual.IsVisibleProperty, border.GetObservable(InputElement.IsPointerOverProperty));

        copyButton.Click += async (_, _) =>
        {
            var text = codeText.Text;
            var clipboard = getClipboard() ?? TopLevel.GetTopLevel(copyButton)?.Clipboard;
            if (clipboard is not null && !string.IsNullOrEmpty(text))
            {
                await clipboard.SetTextAsync(text);
            }
        };

        border.Child = null;
        var wrapper = new Panel();
        wrapper.Children.Add(scrollViewer);
        wrapper.Children.Add(copyButton);
        border.Child = wrapper;
        return true;
    }

    readonly Panel _container = new() { IsVisible = false };
    readonly List<ViewerSlot> _slots = new(MaxCachedViewers);
    readonly ViewerContextActions _actions;
    ViewerSlot? _activeSlot;
    long _usageTick;
    bool _multiClick;

    public Control Control => _container;

    public bool IsVisible
    {
        get => _container.IsVisible;
        set => _container.IsVisible = value;
    }

    public NativeMarkdownHost(ViewerContextActions actions)
    {
        _actions = actions;

        AvaloniaEditThemeLoader.EnsureLoaded();
        // Crea un primer visor en blanco para precalentar estilos y plantilla en la inicialización
        _activeSlot = CreateSlot();
    }

    ViewerSlot CreateSlot()
    {
        var viewer = new MarkdownScrollViewer
        {
            SelectionEnabled = true,
            IsVisible = false,
            MarkdownStyle = new Styles
            {
                new AppendixOfFluentTheme(),
                new StyleInclude(new Uri("avares://MdViewer/Views/MainWindow.axaml"))
                {
                    Source = new Uri("avares://MdViewer/Styles/GithubMarkdown.axaml"),
                },
            },
        };

        var svStyle = new Style(x => x.OfType<MarkdownScrollViewer>().Descendant().OfType<ScrollViewer>());
        svStyle.Setters.Add(new Setter(ScrollViewer.AllowAutoHideProperty, false));
        viewer.Styles.Add(svStyle);
        viewer.Bind(MarkdownScrollViewer.SelectionBrushProperty, viewer.GetResourceObservable("ViewerSelectionBrush"));

        var slot = new ViewerSlot(this, viewer);
        Owners.AddOrUpdate(viewer, slot);

        viewer.AddHandler(InputElement.KeyDownEvent, (_, e) => OnViewerKeyDown(viewer, e), RoutingStrategies.Tunnel);
        viewer.AddHandler(InputElement.PointerPressedEvent, (_, e) => SelectWordOrParagraph(viewer, e), RoutingStrategies.Tunnel);
        viewer.AddHandler(InputElement.PointerReleasedEvent, KeepMultiClickSelection, RoutingStrategies.Tunnel);
        viewer.AddHandler(ScrollViewer.ScrollChangedEvent, (_, e) => OnViewerScrollChanged(slot, e));
        viewer.ContextMenu = CreateViewerContextMenu(viewer);
        viewer.SizeChanged += (_, _) => UpdateSlotCopyButtonPositions(slot);
        viewer.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == nameof(MarkdownScrollViewer.Markdown) && !slot.SuppressNextMarkdownEvent)
            {
                slot.DocumentPanel = null;
                slot.AppliedWidth = 0;
                Dispatcher.UIThread.Post(() =>
                {
                    ApplyWidthToSlot(slot, _actions.GetWidth());
                    if (slot.PendingScrollOffset is { } savedOffset)
                    {
                        slot.PendingScrollOffset = null;
                        var sv = GetMainScrollViewer(slot);
                        if (sv is not null)
                        {
                            sv.Offset = savedOffset;
                        }
                    }
                    UpdateSlotCopyButtonPositions(slot);
                }, DispatcherPriority.Loaded);
            }
        };

        _slots.Add(slot);
        _container.Children.Add(viewer);
        return slot;
    }

    public void SetContent(string markdown, string? assetPathRoot, object? documentKey = null)
    {
        var targetWidth = _actions.GetWidth();

        if (_activeSlot is { } current && SameDocument(current, markdown, assetPathRoot))
        {
            if (documentKey is not null) current.DocumentKey = new WeakReference<object>(documentKey);
            current.Viewer.IsVisible = true;
            current.LastUsedTick = ++_usageTick;
            ApplyWidthToSlot(current, targetWidth);
            return;
        }

        // Busca en caché un visor ya renderizado con este mismo documento y carpeta
        var hit = _slots.FirstOrDefault(s => SameDocument(s, markdown, assetPathRoot));
        if (hit is not null)
        {
            if (documentKey is not null) hit.DocumentKey = new WeakReference<object>(documentKey);
            SwitchActiveSlot(hit);
            ApplyWidthToSlot(hit, targetWidth);
            UpdateSlotCopyButtonPositions(hit);
            return;
        }

        // Si el documento ya tiene un slot (p. ej. recarga externa en vivo), lo reutilizamos preservando el scroll
        ViewerSlot? sameDocSlot = null;
        if (documentKey is not null)
        {
            sameDocSlot = _slots.FirstOrDefault(s =>
                s.DocumentKey is { } wr && wr.TryGetTarget(out var k) && ReferenceEquals(k, documentKey));
        }

        Vector? preservedOffset = null;
        if (sameDocSlot is not null)
        {
            var sv = GetMainScrollViewer(sameDocSlot);
            if (sv is not null && (sv.Offset.X > 0 || sv.Offset.Y > 0))
            {
                preservedOffset = sv.Offset;
            }
        }

        // Selecciona el slot del mismo documento, uno vacío o el menos usado recientemente
        var target = sameDocSlot
            ?? _slots.FirstOrDefault(s => string.IsNullOrEmpty(s.Markdown))
            ?? (_slots.Count < MaxCachedViewers
                ? CreateSlot()
                : _slots.OrderBy(s => s.LastUsedTick).First());

        SwitchActiveSlot(target);

        // Si cambia AssetPathRoot en un visor reutilizado, limpia primero Markdown sin encolar doble layout
        if (!string.Equals(target.Viewer.AssetPathRoot, assetPathRoot, StringComparison.Ordinal))
        {
            if (!string.IsNullOrEmpty(target.Viewer.Markdown))
            {
                target.SuppressNextMarkdownEvent = true;
                target.Viewer.Markdown = string.Empty;
                target.SuppressNextMarkdownEvent = false;
            }
            target.Viewer.AssetPathRoot = assetPathRoot;
        }

        target.DocumentPanel = null;
        target.AppliedWidth = 0;
        target.PendingScrollOffset = preservedOffset;
        target.DocumentKey = documentKey is not null ? new WeakReference<object>(documentKey) : null;
        target.CopyButtons.Clear();
        target.AssetPathRoot = assetPathRoot;
        target.Markdown = markdown;
        target.Viewer.Markdown = markdown;
    }

    static ScrollViewer? GetMainScrollViewer(ViewerSlot slot)
    {
        if (slot.ScrollViewer is { } cached && cached.IsAttachedToVisualTree())
            return cached;

        var sv = slot.Viewer.GetVisualDescendants()
            .OfType<ScrollViewer>()
            .FirstOrDefault(s => !IsInternalCodeScrollViewer(s));
        slot.ScrollViewer = sv;
        return sv;
    }

    static bool SameDocument(ViewerSlot slot, string markdown, string? assetPathRoot) =>
        string.Equals(slot.AssetPathRoot, assetPathRoot, StringComparison.Ordinal)
        && (ReferenceEquals(slot.Markdown, markdown) || string.Equals(slot.Markdown, markdown, StringComparison.Ordinal));

    void SwitchActiveSlot(ViewerSlot next)
    {
        if (_activeSlot is not null && !ReferenceEquals(_activeSlot, next))
        {
            _activeSlot.Viewer.IsVisible = false;
        }
        next.Viewer.IsVisible = true;
        next.LastUsedTick = ++_usageTick;
        _activeSlot = next;
    }

    // El ancho se asigna directo al panel del documento (una sola propiedad) para que arrastrar sea fluido.
    public void ApplyWidth(double width)
    {
        if (_activeSlot is not null)
        {
            ApplyWidthToSlot(_activeSlot, width);
        }
    }

    static void ApplyWidthToSlot(ViewerSlot slot, double width)
    {
        var rounded = Math.Round(width / 2) * 2;
        var panel = slot.DocumentPanel;
        if (panel is null || !panel.IsAttachedToVisualTree())
        {
            panel = slot.Viewer.GetVisualDescendants().OfType<StackPanel>()
                .FirstOrDefault(p => p.Classes.Contains("Markdown_Avalonia_MarkdownViewer"));
            slot.DocumentPanel = panel;
        }

        if (panel is not null && Math.Abs(slot.AppliedWidth - rounded) > 0.5)
        {
            panel.MaxWidth = rounded;
            slot.AppliedWidth = rounded;
        }
    }

    /// <summary>
    /// Calcula el desplazamiento vertical (RenderTransform Y) para mantener el botón de copiar visible dentro
    /// del viewport cuando un bloque de código excede el alto de la pantalla.
    /// </summary>
    internal static double ComputeStickyOffset(
        double containerTopInViewport,
        double containerHeight,
        double buttonTopInContainer,
        double buttonHeight,
        double topMargin = StickyTopMargin)
    {
        if (containerHeight <= 0 || buttonHeight <= 0) return 0;
        var maxOffset = Math.Max(0, containerHeight - buttonTopInContainer - buttonHeight);
        var desired = topMargin - containerTopInViewport - buttonTopInContainer;
        return Math.Round(Math.Clamp(desired, 0, maxOffset));
    }

    void AttachCopyButton(ViewerSlot slot, Button button)
    {
        button.ZIndex = 10;
        if (!slot.CopyButtons.Add(button))
        {
            UpdateCopyButtonPosition(slot, button);
            return;
        }

        void OnButtonPropertyChanged(object? s, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty || e.Property == Visual.BoundsProperty)
            {
                UpdateCopyButtonPosition(slot, button);
            }
        }

        void OnButtonUnloaded(object? s, RoutedEventArgs e)
        {
            button.PropertyChanged -= OnButtonPropertyChanged;
            button.Unloaded -= OnButtonUnloaded;
            slot.CopyButtons.Remove(button);
        }

        button.PropertyChanged += OnButtonPropertyChanged;
        button.Unloaded += OnButtonUnloaded;
        UpdateCopyButtonPosition(slot, button);
        Dispatcher.UIThread.Post(() => UpdateCopyButtonPosition(slot, button), DispatcherPriority.Render);
    }

    static bool IsInternalCodeScrollViewer(ScrollViewer sv) =>
        sv.Classes.Contains("CodeBlock") || sv.FindAncestorOfType<AvaloniaEdit.TextEditor>() is not null;

    static void OnViewerScrollChanged(ViewerSlot slot, ScrollChangedEventArgs e)
    {
        if (e.Source is not ScrollViewer sv) return;
        // Ignora los ScrollViewer horizontales internos de cada bloque de código (TextEditor o bloque plano)
        if (IsInternalCodeScrollViewer(sv)) return;

        slot.ScrollViewer = sv;
        UpdateSlotCopyButtonPositions(slot);
    }

    static void UpdateSlotCopyButtonPositions(ViewerSlot slot)
    {
        foreach (var button in slot.CopyButtons)
        {
            UpdateCopyButtonPosition(slot, button);
        }
    }

    static void UpdateCopyButtonPosition(ViewerSlot slot, Button button)
    {
        if (!button.IsVisible || button.Parent is not Control container) return;

        var sv = slot.ScrollViewer;
        if (sv is null || !sv.IsAttachedToVisualTree())
        {
            sv = button.FindAncestorOfType<ScrollViewer>();
            while (sv is not null && IsInternalCodeScrollViewer(sv))
            {
                sv = sv.FindAncestorOfType<ScrollViewer>();
            }
            slot.ScrollViewer = sv;
        }

        if (sv is null) return;

        var topPoint = container.TranslatePoint(new Point(0, 0), sv);
        if (topPoint is null) return;

        var offsetY = ComputeStickyOffset(
            topPoint.Value.Y,
            container.Bounds.Height,
            button.Bounds.Top,
            button.Bounds.Height);

        if (button.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            button.RenderTransform = transform;
        }

        if (Math.Abs(transform.Y - offsetY) > 0.5)
        {
            transform.Y = offsetY;
        }
    }

    void SelectWordOrParagraph(MarkdownScrollViewer viewer, PointerPressedEventArgs e)
    {
        _multiClick = false;
        if (e.ClickCount < 2 || !e.GetCurrentPoint(viewer).Properties.IsLeftButtonPressed) return;

        try
        {
            CTextBlock? block = null;
            if (e.Source is Visual source &&
                source.FindAncestorOfType<CTextBlock>(includeSelf: true) is { } direct &&
                !direct.Classes.Contains("ListMarker") &&
                new Rect(direct.Bounds.Size).Contains(e.GetPosition(direct)))
            {
                block = direct;
            }
            else
            {
                foreach (var candidate in viewer.GetVisualDescendants().OfType<CTextBlock>())
                {
                    if (!candidate.Classes.Contains("ListMarker") &&
                        new Rect(candidate.Bounds.Size).Contains(e.GetPosition(candidate)))
                    {
                        block = candidate;
                        break;
                    }
                }
            }
            if (block is null) return;

            foreach (var other in viewer.GetVisualDescendants().OfType<CTextBlock>()) other.ClearSelection();
            var text = block.Text;
            if (string.IsNullOrEmpty(text)) return;

            if (e.ClickCount >= 3)
            {
                try
                {
                    block.Select(0, text.Length);
                }
                catch (ArgumentOutOfRangeException)
                {
                    if (text.Length > 1) block.Select(0, text.Length - 1);
                }
            }
            else
            {
                var point = e.GetPosition(block);
                try
                {
                    block.Select(block.CalcuatePointerFrom(point.X, point.Y), block.GetEnd());
                }
                catch (Exception)
                {
                    return;
                }

                var index = Math.Clamp(block.Selection?.From ?? 0, 0, text.Length);
                int start = index, end = index;
                while (start > 0 && IsWordChar(text[start - 1])) start--;
                while (end < text.Length && IsWordChar(text[end])) end++;

                if (end > start)
                {
                    try
                    {
                        block.Select(start, end);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        if (end - 1 > start) block.Select(start, end - 1);
                        else block.ClearSelection();
                    }
                }
                else
                {
                    block.ClearSelection();
                }
            }

            _multiClick = true;
            e.Handled = true;
        }
        catch (Exception)
        {
            _multiClick = false;
        }
    }

    void KeepMultiClickSelection(object? sender, PointerReleasedEventArgs e)
    {
        if (!_multiClick) return;
        _multiClick = false;
        e.Handled = true;
    }

    ContextMenu CreateViewerContextMenu(MarkdownScrollViewer viewer)
    {
        var copyItem = new MenuItem
        {
            Header = "Copiar",
            InputGesture = new KeyGesture(Key.C, KeyModifiers.Control),
        };
        copyItem.Click += (_, _) => TryCopySelectedText(viewer);

        var selectAllItem = new MenuItem
        {
            Header = "Seleccionar todo",
            InputGesture = new KeyGesture(Key.A, KeyModifiers.Control),
        };
        selectAllItem.Click += (_, _) => SelectAllText(viewer);

        var copyAllMdItem = new MenuItem { Header = "Copiar contenido Markdown" };
        copyAllMdItem.Click += (_, _) => _ = _actions.CopyAllMarkdown();

        var editItem = new MenuItem { Header = "Editar documento" };
        editItem.Click += (_, _) => _actions.EditDocument();

        var exportItem = new MenuItem { Header = "Exportar..." };
        exportItem.Click += (_, _) => _actions.ExportDocument();

        var revealItem = new MenuItem { Header = "Mostrar en el explorador de archivos" };
        revealItem.Click += (_, _) => _actions.RevealInExplorer();

        var menu = new ContextMenu
        {
            Items =
            {
                copyItem,
                selectAllItem,
                copyAllMdItem,
                new Separator(),
                editItem,
                exportItem,
                revealItem,
            },
        };
        menu.Opening += (_, _) =>
        {
            copyItem.IsEnabled = HasSelectedText(viewer);
            revealItem.IsEnabled = _actions.CanRevealInExplorer();
        };
        return menu;
    }

    static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    static bool HasSelectedText(MarkdownScrollViewer viewer)
    {
        foreach (var element in viewer.GetVisualDescendants())
        {
            if (element is CTextBlock { Selection: { } sel } block && sel.To > sel.From && !block.Classes.Contains("ListMarker"))
                return true;
            if (element is AvaloniaEdit.TextEditor { SelectionLength: > 0 })
                return true;
        }
        return false;
    }

    static string GetSelectedText(MarkdownScrollViewer viewer)
    {
        string? first = null;
        List<string>? parts = null;
        foreach (var element in viewer.GetVisualDescendants())
        {
            string? fragment = null;
            if (element is CTextBlock { Selection: { } sel } block && sel.To > sel.From && !block.Classes.Contains("ListMarker"))
                fragment = block.Text[sel.From..Math.Min(sel.To, block.Text.Length)];
            else if (element is AvaloniaEdit.TextEditor { SelectionLength: > 0 } code)
                fragment = code.SelectedText;

            if (fragment is null) continue;
            if (first is null)
            {
                first = fragment;
            }
            else
            {
                parts ??= [first];
                parts.Add(fragment);
            }
        }

        return parts is not null ? string.Join(Environment.NewLine, parts) : first ?? string.Empty;
    }

    static void SelectAllText(MarkdownScrollViewer viewer)
    {
        foreach (var element in viewer.GetVisualDescendants())
        {
            if (element is CTextBlock block && !block.Classes.Contains("ListMarker"))
            {
                var text = block.Text;
                if (string.IsNullOrEmpty(text)) continue;
                try
                {
                    block.Select(0, text.Length);
                }
                catch (ArgumentOutOfRangeException)
                {
                    if (text.Length > 1) block.Select(0, text.Length - 1);
                }
            }
            else if (element is AvaloniaEdit.TextEditor code)
            {
                code.SelectAll();
            }
        }
    }

    bool TryCopySelectedText(MarkdownScrollViewer viewer)
    {
        var selected = GetSelectedText(viewer);
        if (selected.Length == 0) return false;

        var clipboard = _actions.GetClipboard();
        if (clipboard is null) return false;

        _ = clipboard.SetTextAsync(selected);
        return true;
    }

    void OnViewerKeyDown(MarkdownScrollViewer viewer, KeyEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;

        if (e.Key == Key.A)
        {
            SelectAllText(viewer);
            e.Handled = true;
        }
        else if (e.Key == Key.C && TryCopySelectedText(viewer))
        {
            e.Handled = true;
        }
    }
}
