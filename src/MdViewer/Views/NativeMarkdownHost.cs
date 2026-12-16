using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ColorTextBlock.Avalonia;
using Markdown.Avalonia;
using Markdown.Avalonia.SyntaxHigh.StyleCollections;

namespace MdViewer.Views;

internal interface INativeMarkdownHost
{
    Control Control { get; }
    bool IsVisible { get; set; }
    void SetContent(string markdown, string? assetPathRoot);
    void ApplyWidth(double width);
}

/// <summary>
/// Aloja Markdown.Avalonia y AvaloniaEdit (bloques de código) bajo demanda para evitar cargar sus ensamblados al arrancar.
/// </summary>
internal sealed class NativeMarkdownHost : INativeMarkdownHost
{
    const double StickyTopMargin = 12;

    static readonly ConditionalWeakTable<MarkdownScrollViewer, NativeMarkdownHost> Owners = new();
    static Geometry? _copyIcon;

    // Markdown.Avalonia crea por código el botón de copiar de los bloques de código con el texto "Copy"
    // (LoadedEvent es directo en Avalonia, por eso se captura con AddClassHandler y se enlaza al host dueño).
    static NativeMarkdownHost() => Control.LoadedEvent.AddClassHandler<Button>((button, _) =>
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
            Owners.TryGetValue(viewer, out var host))
        {
            host.AttachCopyButton(button);
        }
    });

    readonly MarkdownScrollViewer _viewer;
    readonly Func<IClipboard?> _getClipboard;
    readonly Func<double> _getWidth;
    readonly HashSet<Button> _copyButtons = [];
    ScrollViewer? _scrollViewer;
    bool _multiClick;

    public Control Control => _viewer;

    public bool IsVisible
    {
        get => _viewer.IsVisible;
        set => _viewer.IsVisible = value;
    }

    public NativeMarkdownHost(Func<IClipboard?> getClipboard, Func<double> getWidth)
    {
        _getClipboard = getClipboard;
        _getWidth = getWidth;

        AvaloniaEditThemeLoader.EnsureLoaded();

        _viewer = new MarkdownScrollViewer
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
        Owners.AddOrUpdate(_viewer, this);

        var svStyle = new Style(x => x.OfType<MarkdownScrollViewer>().Descendant().OfType<ScrollViewer>());
        svStyle.Setters.Add(new Setter(ScrollViewer.AllowAutoHideProperty, false));
        _viewer.Styles.Add(svStyle);
        _viewer.Bind(MarkdownScrollViewer.SelectionBrushProperty, _viewer.GetResourceObservable("ViewerSelectionBrush"));

        _viewer.AddHandler(InputElement.KeyDownEvent, CopyViewerSelection, RoutingStrategies.Tunnel);
        _viewer.AddHandler(InputElement.PointerPressedEvent, SelectWordOrParagraph, RoutingStrategies.Tunnel);
        _viewer.AddHandler(InputElement.PointerReleasedEvent, KeepMultiClickSelection, RoutingStrategies.Tunnel);
        _viewer.AddHandler(ScrollViewer.ScrollChangedEvent, OnViewerScrollChanged);
        _viewer.SizeChanged += (_, _) => UpdateAllCopyButtonPositions();
        _viewer.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == nameof(MarkdownScrollViewer.Markdown))
            {
                Dispatcher.UIThread.Post(() =>
                {
                    ApplyWidth(_getWidth());
                    UpdateAllCopyButtonPositions();
                }, DispatcherPriority.Loaded);
            }
        };
    }

    public void SetContent(string markdown, string? assetPathRoot)
    {
        if (!string.Equals(_viewer.AssetPathRoot, assetPathRoot, StringComparison.Ordinal))
        {
            _viewer.AssetPathRoot = assetPathRoot;
        }
        if (!ReferenceEquals(_viewer.Markdown, markdown))
        {
            _viewer.Markdown = markdown;
        }
    }

    // El ancho se asigna directo al panel del documento (una sola propiedad) para que arrastrar sea fluido.
    public void ApplyWidth(double width)
    {
        var panel = _viewer.GetVisualDescendants().OfType<StackPanel>()
            .FirstOrDefault(p => p.Classes.Contains("Markdown_Avalonia_MarkdownViewer"));
        if (panel is not null)
        {
            panel.MaxWidth = Math.Round(width / 2) * 2;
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

    void AttachCopyButton(Button button)
    {
        button.ZIndex = 10;
        if (!_copyButtons.Add(button))
        {
            UpdateCopyButtonPosition(button);
            return;
        }

        void OnButtonPropertyChanged(object? s, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.IsVisibleProperty || e.Property == Visual.BoundsProperty)
            {
                UpdateCopyButtonPosition(button);
            }
        }

        void OnButtonUnloaded(object? s, RoutedEventArgs e)
        {
            button.PropertyChanged -= OnButtonPropertyChanged;
            button.Unloaded -= OnButtonUnloaded;
            _copyButtons.Remove(button);
        }

        button.PropertyChanged += OnButtonPropertyChanged;
        button.Unloaded += OnButtonUnloaded;
        UpdateCopyButtonPosition(button);
        Dispatcher.UIThread.Post(() => UpdateCopyButtonPosition(button), DispatcherPriority.Render);
    }

    void OnViewerScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (e.Source is not ScrollViewer sv) return;
        // Ignora los ScrollViewer horizontales internos de cada bloque de código (TextEditor)
        if (sv.FindAncestorOfType<AvaloniaEdit.TextEditor>() is not null) return;

        _scrollViewer = sv;
        UpdateAllCopyButtonPositions();
    }

    void UpdateAllCopyButtonPositions()
    {
        foreach (var button in _copyButtons)
        {
            UpdateCopyButtonPosition(button);
        }
    }

    void UpdateCopyButtonPosition(Button button)
    {
        if (!button.IsVisible || button.Parent is not Control container) return;

        var sv = _scrollViewer;
        if (sv is null || !sv.IsAttachedToVisualTree())
        {
            sv = button.FindAncestorOfType<ScrollViewer>();
            while (sv is not null && sv.FindAncestorOfType<AvaloniaEdit.TextEditor>() is not null)
            {
                sv = sv.FindAncestorOfType<ScrollViewer>();
            }
            _scrollViewer = sv;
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

    void SelectWordOrParagraph(object? sender, PointerPressedEventArgs e)
    {
        _multiClick = false;
        if (e.ClickCount < 2 || !e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed) return;

        try
        {
            var blocks = _viewer.GetVisualDescendants().OfType<CTextBlock>().ToList();
            var block = blocks.FirstOrDefault(b => !b.Classes.Contains("ListMarker") && new Rect(b.Bounds.Size).Contains(e.GetPosition(b)));
            if (block is null) return;

            foreach (var other in blocks) other.ClearSelection();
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

    static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    async void CopyViewerSelection(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        var clipboard = _getClipboard();
        if (clipboard is null) return;

        var parts = new List<string>();
        foreach (var element in _viewer.GetVisualDescendants())
        {
            if (element is CTextBlock { Selection: { } sel } block && sel.To > sel.From && !block.Classes.Contains("ListMarker"))
                parts.Add(block.Text[sel.From..Math.Min(sel.To, block.Text.Length)]);
            else if (element is AvaloniaEdit.TextEditor { SelectionLength: > 0 } code)
                parts.Add(code.SelectedText);
        }
        if (parts.Count == 0) return;
        e.Handled = true;
        await clipboard.SetTextAsync(string.Join(Environment.NewLine, parts));
    }
}
