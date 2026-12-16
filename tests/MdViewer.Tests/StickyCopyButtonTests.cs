using System;
using System.IO;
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
    }
}
