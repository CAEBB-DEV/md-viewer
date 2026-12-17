using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.TextMate;
using MdViewer.ViewModels;
using TextMateSharp.Grammars;

namespace MdViewer.Views;

internal interface IMarkdownEditorHost
{
    Control Control { get; }
    bool IsVisible { get; set; }
    void ShowNode(FsNode? node, Action<FsNode> onDirty);
    void SyncExternalText(FsNode node, string text);
    string? GetNodeText(FsNode node);
    void ApplyTheme(bool isDark);
    void Focus();
}

/// <summary>
/// Aloja AvaloniaEdit y las gramáticas TextMate bajo demanda la primera vez que el usuario edita un documento.
/// </summary>
internal sealed class MarkdownEditorHost : IMarkdownEditorHost
{
    readonly TextEditor _editor;
    readonly TextDocument _emptyDocument = new();
    Task<RegistryOptions>? _registryTask;
    RegistryOptions? _registry;
    TextMate.Installation? _textMate;
    bool _suppressChange;
    bool _isDark;
    Action<FsNode>? _onDirty;

    public Control Control => _editor;

    public bool IsVisible
    {
        get => _editor.IsVisible;
        set => _editor.IsVisible = value;
    }

    public MarkdownEditorHost(bool isDark)
    {
        _isDark = isDark;
        AvaloniaEditThemeLoader.EnsureLoaded();

        _editor = new TextEditor
        {
            Document = _emptyDocument,
            Padding = new Thickness(8, 8, 0, 0),
            ShowLineNumbers = true,
            WordWrap = true,
            FontSize = 14,
            FontFamily = new FontFamily("Cascadia Code,Consolas,Menlo,DejaVu Sans Mono,monospace"),
            IsVisible = false,
        };

        var svStyle = new Style(x => x.OfType<TextEditor>().Descendant().OfType<ScrollViewer>());
        svStyle.Setters.Add(new Setter(ScrollViewer.AllowAutoHideProperty, false));
        _editor.Styles.Add(svStyle);

        InstallHighlighting();
    }

    public void ShowNode(FsNode? node, Action<FsNode> onDirty)
    {
        _onDirty = onDirty;
        if (node is null)
        {
            _editor.Document = _emptyDocument;
            return;
        }

        if (node.EditorDocument is not TextDocument doc)
        {
            doc = new TextDocument(node.Content ?? "");
            doc.TextChanged += (_, _) =>
            {
                if (!_suppressChange) _onDirty?.Invoke(node);
            };
            node.EditorDocument = doc;
        }
        else if (!node.IsDirty)
        {
            var expected = node.Content ?? "";
            if (doc.TextLength != expected.Length || doc.Text != expected)
            {
                SyncExternalText(node, expected);
            }
        }

        if (!ReferenceEquals(_editor.Document, doc))
        {
            _editor.Document = doc;
        }
    }

    public string? GetNodeText(FsNode node) =>
        node.EditorDocument is TextDocument doc ? doc.Text : null;

    public void SyncExternalText(FsNode node, string text)
    {
        if (node.EditorDocument is not TextDocument doc) return;
        if (doc.TextLength == text.Length && doc.Text == text) return;
        _suppressChange = true;
        try
        {
            doc.Text = text;
            doc.UndoStack.ClearAll();
        }
        finally
        {
            _suppressChange = false;
        }
    }

    public void ApplyTheme(bool isDark)
    {
        _isDark = isDark;
        if (_textMate is not null && _registry is not null)
        {
            _textMate.SetTheme(_registry.LoadTheme(_isDark ? ThemeName.DarkPlus : ThemeName.LightPlus));
        }
    }

    public void Focus() => _editor.Focus();

    async void InstallHighlighting()
    {
        if (_textMate is not null) return;
        var registry = await (_registryTask ??= Task.Run(() => new RegistryOptions(ThemeName.LightPlus)));
        if (_textMate is not null) return;
        _registry = registry;
        _textMate = _editor.InstallTextMate(registry);
        _textMate.SetGrammar(registry.GetScopeByLanguageId("markdown"));
        ApplyTheme(_isDark);
    }
}
