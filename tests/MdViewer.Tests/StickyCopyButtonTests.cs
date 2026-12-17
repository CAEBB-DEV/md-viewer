using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using MdViewer.Views;
using Xunit;

namespace MdViewer.Tests;

public sealed class StickyCopyButtonTests
{
    [Fact]
    public void ComputeStickyOffset_StaysZeroWhenCodeBlockTopIsVisible()
    {
        var offset = NativeMarkdownHost.ComputeStickyOffset(
            containerTopInViewport: 120,
            containerHeight: 900,
            buttonTopInContainer: 18,
            buttonHeight: 28,
            topMargin: 12);

        Assert.Equal(0, offset);
    }

    [Fact]
    public void ComputeStickyOffset_TracksViewportTopWhenScrolledMidBlock()
    {
        // Bloque desplazado 300 px arriba del viewport -> botón debe bajar 294 px para quedar a 12 px del borde superior
        var offset = NativeMarkdownHost.ComputeStickyOffset(
            containerTopInViewport: -300,
            containerHeight: 1500,
            buttonTopInContainer: 18,
            buttonHeight: 28,
            topMargin: 12);

        Assert.Equal(294, offset);
    }

    [Fact]
    public void ComputeStickyOffset_ClampsAtBottomOfCodeBlock()
    {
        // Casi todo el bloque salió por arriba: el botón no debe salirse por debajo del bloque
        var offset = NativeMarkdownHost.ComputeStickyOffset(
            containerTopInViewport: -1490,
            containerHeight: 1500,
            buttonTopInContainer: 18,
            buttonHeight: 28,
            topMargin: 12);

        Assert.Equal(1500 - 18 - 28, offset);
    }

    [Fact]
    public void ComputeStickyOffset_ReturnsZeroForDegenerateSizes()
    {
        Assert.Equal(0, NativeMarkdownHost.ComputeStickyOffset(-200, 0, 18, 28));
        Assert.Equal(0, NativeMarkdownHost.ComputeStickyOffset(-200, 500, 18, 0));
    }

    [Fact]
    public void MarkdownHtml_AndPreviewCss_IncludeStickyCodeToolbar()
    {
        var cssPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "MdViewer", "Assets", "preview.css"));
        var css = File.ReadAllText(cssPath);
        var html = MarkdownHtml.ToHtml("<p>Hola</p>\n\n```csharp\nConsole.WriteLine(1);\n```", css, "", dark: false, maxWidth: 980);

        Assert.Contains(".code-toolbar", html, StringComparison.Ordinal);
        Assert.Contains("position: sticky", html, StringComparison.Ordinal);
        Assert.Contains("wrap.className = 'code-block'", html, StringComparison.Ordinal);
        Assert.Contains("doc-actions", html, StringComparison.Ordinal);
        Assert.Contains("mdviewer://edit", html, StringComparison.Ordinal);
        Assert.Contains("mdviewer://copy-md", html, StringComparison.Ordinal);
        Assert.Contains("mdviewer://export", html, StringComparison.Ordinal);
        Assert.Contains("mdviewer://reveal", html, StringComparison.Ordinal);
        Assert.Contains("data-can-reveal=\"false\"", html, StringComparison.Ordinal);
        Assert.Contains(".ctx-menu", html, StringComparison.Ordinal);
        Assert.Contains("id=\"btn-save\" href=\"mdviewer://save\" title=\"Guardar (Ctrl+S)\" aria-label=\"Guardar\" class=\"hidden\"", html, StringComparison.Ordinal);

        var htmlWithSave = MarkdownHtml.ToHtml("<p>Hola</p>", css, "", dark: false, maxWidth: 980, canSave: true, canReveal: true);
        Assert.Contains("id=\"btn-save\" href=\"mdviewer://save\" title=\"Guardar (Ctrl+S)\" aria-label=\"Guardar\">", htmlWithSave, StringComparison.Ordinal);
        Assert.Contains("data-can-reveal=\"true\"", htmlWithSave, StringComparison.Ordinal);
    }

    [Fact]
    public void AttachPlainCodeBlockCopyButton_WrapsPlainBlockAndIsIdempotent()
    {
        var scrollViewer = new ScrollViewer
        {
            Content = new TextBlock { Text = "echo hola\necho mundo" },
        };
        scrollViewer.Classes.Add("CodeBlock");

        var border = new Border { Child = scrollViewer };
        border.Classes.Add("CodeBlock");

        // Primera llamada: envuelve ScrollViewer + Button.CopyButton en un Panel y permanece oculto hasta hover
        Assert.True(NativeMarkdownHost.AttachPlainCodeBlockCopyButton(border, () => null));
        var wrapper = Assert.IsType<Panel>(border.Child);
        Assert.Equal(2, wrapper.Children.Count);
        Assert.Same(scrollViewer, wrapper.Children[0]);

        var button = Assert.IsType<Button>(wrapper.Children[1]);
        Assert.Contains("CopyButton", button.Classes);
        Assert.Equal(HorizontalAlignment.Right, button.HorizontalAlignment);
        Assert.Equal(VerticalAlignment.Top, button.VerticalAlignment);
        Assert.False(button.IsVisible);

        // Idempotente si vuelve a ejecutarse Loaded sobre el mismo bloque
        Assert.False(NativeMarkdownHost.AttachPlainCodeBlockCopyButton(border, () => null));
        Assert.Single(wrapper.Children.OfType<Button>());
    }
}
