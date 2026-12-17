using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.TextMate;
using MdViewer.ViewModels;
using TextMateSharp.Grammars;

namespace MdViewer.Views;

internal sealed record EditorContextActions(
    Action<EditorStatus> OnStatusChanged,
    Func<Task> CopyAllMarkdown,
    Action OpenGoToLine,
    Action ExitEditMode,
    Func<bool> CanSave,
    Action SaveDocument,
    Func<bool> CanRevealInExplorer,
    Action RevealInExplorer);

internal interface IMarkdownEditorHost
{
    Control Control { get; }
    bool IsVisible { get; set; }
    void ShowNode(FsNode? node, Action<FsNode> onDirty);
    void SyncExternalText(FsNode node, string text);
    string? GetNodeText(FsNode node);
    void GoToLine(int line, int column);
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
    readonly EditorContextActions _actions;
    Task<RegistryOptions>? _registryTask;
    RegistryOptions? _registry;
    TextMate.Installation? _textMate;
    bool _suppressChange;
    bool _statusPending;
    bool _isDark;
    Action<FsNode>? _onDirty;

    public Control Control => _editor;

    public bool IsVisible
    {
        get => _editor.IsVisible;
        set => _editor.IsVisible = value;
    }

    public MarkdownEditorHost(bool isDark, EditorContextActions actions)
    {
        _isDark = isDark;
        _actions = actions;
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

        _editor.TextArea.Caret.PositionChanged += (_, _) => ScheduleStatusReport();
        _editor.TextArea.SelectionChanged += (_, _) => ScheduleStatusReport();
        _editor.TextChanged += (_, _) => ScheduleStatusReport();
        _editor.ContextMenu = CreateEditorContextMenu();

        InstallHighlighting();
    }

    public void ShowNode(FsNode? node, Action<FsNode> onDirty)
    {
        _onDirty = onDirty;
        if (node is null)
        {
            _editor.Document = _emptyDocument;
            ReportStatusNow();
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
            SyncExternalText(node, node.Content ?? "");
        }

        if (!ReferenceEquals(_editor.Document, doc))
        {
            _editor.Document = doc;
        }

        ReportStatusNow();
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

        if (ReferenceEquals(_editor.Document, doc))
            ReportStatusNow();
    }

    public void GoToLine(int line, int column)
    {
        var doc = _editor.Document;
        if (doc is null) return;

        var clampedLine = Math.Clamp(line, 1, Math.Max(1, doc.LineCount));
        var docLine = doc.GetLineByNumber(clampedLine);
        var clampedColumn = Math.Clamp(column, 1, docLine.Length + 1);

        _editor.SelectionLength = 0;
        _editor.CaretOffset = docLine.Offset + clampedColumn - 1;
        _editor.ScrollTo(clampedLine, clampedColumn);
        _editor.Focus();
        ReportStatusNow();
    }

    void ScheduleStatusReport()
    {
        if (!_editor.IsVisible || _statusPending) return;
        _statusPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _statusPending = false;
            if (_editor.IsVisible) ReportStatusNow();
        }, DispatcherPriority.Background);
    }

    void ReportStatusNow()
    {
        var doc = _editor.Document;
        if (doc is null) return;

        var selLen = _editor.SelectionLength;
        var selLines = 0;
        if (selLen > 0)
        {
            var start = Math.Clamp(_editor.SelectionStart, 0, doc.TextLength);
            var end = Math.Clamp(start + selLen, 0, doc.TextLength);
            var startLine = doc.GetLineByOffset(start).LineNumber;
            var endLineObj = doc.GetLineByOffset(end);
            var endLine = endLineObj.LineNumber;
            var spanLines = endLine - startLine + 1;
            if (end > start && endLineObj.Offset == end && spanLines > 1)
                spanLines--;
            selLines = Math.Max(1, spanLines);
        }

        var caret = _editor.TextArea.Caret;
        _actions.OnStatusChanged(new EditorStatus(
            Line: Math.Max(1, caret.Line),
            Column: Math.Max(1, caret.Column),
            LineCount: Math.Max(1, doc.LineCount),
            CharacterCount: doc.TextLength,
            SelectedCharacters: selLen,
            SelectedLines: selLines));
    }

    ContextMenu CreateEditorContextMenu()
    {
        static MenuItem Item(string header, KeyGesture? gesture, Action onClick)
        {
            var item = new MenuItem { Header = header, InputGesture = gesture };
            item.Click += (_, _) => onClick();
            return item;
        }

        var undoItem = Item("Deshacer", new KeyGesture(Key.Z, KeyModifiers.Control), () => _editor.Undo());
        var redoItem = Item("Rehacer", new KeyGesture(Key.Y, KeyModifiers.Control), () => _editor.Redo());
        var cutItem = Item("Cortar", new KeyGesture(Key.X, KeyModifiers.Control), () => _editor.Cut());
        var copyItem = Item("Copiar", new KeyGesture(Key.C, KeyModifiers.Control), () => _editor.Copy());
        var pasteItem = Item("Pegar", new KeyGesture(Key.V, KeyModifiers.Control), () => _editor.Paste());
        var deleteItem = Item("Eliminar", new KeyGesture(Key.Delete), () =>
        {
            if (_editor.SelectionLength > 0)
                _editor.Document.Remove(_editor.SelectionStart, _editor.SelectionLength);
        });
        var selectAllItem = Item("Seleccionar todo", new KeyGesture(Key.A, KeyModifiers.Control), () => _editor.SelectAll());
        var copyAllMdItem = Item("Copiar contenido Markdown", null, () => _ = _actions.CopyAllMarkdown());

        var goToLineItem = Item("Ir a línea...", new KeyGesture(Key.G, KeyModifiers.Control), () => _actions.OpenGoToLine());
        var previewItem = Item("Vista previa", null, () => _actions.ExitEditMode());
        var saveItem = Item("Guardar", new KeyGesture(Key.S, KeyModifiers.Control), () => _actions.SaveDocument());
        var revealItem = Item("Mostrar en el explorador de archivos", null, () => _actions.RevealInExplorer());

        var menu = new ContextMenu
        {
            Items =
            {
                undoItem,
                redoItem,
                new Separator(),
                cutItem,
                copyItem,
                pasteItem,
                deleteItem,
                new Separator(),
                selectAllItem,
                copyAllMdItem,
                new Separator(),
                goToLineItem,
                previewItem,
                saveItem,
                revealItem,
            },
        };

        menu.Opening += (_, _) =>
        {
            var hasSelection = _editor.SelectionLength > 0;
            undoItem.IsEnabled = _editor.CanUndo;
            redoItem.IsEnabled = _editor.CanRedo;
            cutItem.IsEnabled = hasSelection;
            copyItem.IsEnabled = hasSelection;
            deleteItem.IsEnabled = hasSelection;
            saveItem.IsEnabled = _actions.CanSave();
            revealItem.IsEnabled = _actions.CanRevealInExplorer();
        };

        return menu;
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
