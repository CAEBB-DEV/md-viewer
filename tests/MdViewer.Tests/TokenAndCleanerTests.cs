using System;
using System.Collections.Generic;
using MdViewer.Conversion;
using Xunit;

namespace MdViewer.Tests;

public sealed class TokenAndCleanerTests
{
    [Fact]
    public void TokenEstimator_EstimatesAndFormatsCleanly()
    {
        Assert.Equal(0, TokenEstimator.Estimate(""));
        Assert.Equal(0, TokenEstimator.Estimate("   \n  "));

        var shortTokens = TokenEstimator.Estimate("Hola IA");
        Assert.InRange(shortTokens, 2, 4);

        Assert.Equal("~450 tokens", TokenEstimator.FormatTokens(450));
        Assert.Equal("~1 token", TokenEstimator.FormatTokens(1));
        Assert.Equal("512 B", TokenEstimator.FormatBytes(512));
        Assert.Contains("KB", TokenEstimator.FormatBytes(2048));
    }

    [Fact]
    public void MarkdownCleaner_StripsInvisibleAndCollapsesWhitespace()
    {
        var raw = "\uFEFFHola\u200B   mundo\u00A0cruel   \r\n\r\n\r\n\r\nSegunda   línea\u00AD\r\n\r\n";
        var cleaned = MarkdownCleaner.Clean(raw, new ConversionOptions { CompactWhitespace = true });

        Assert.Equal("Hola mundo cruel\n\nSegunda línea", cleaned);
    }

    [Fact]
    public void MarkdownCleaner_PreservesCodeFenceSpacing()
    {
        var raw = "Texto   previo\n\n```csharp\nvar   x = 1;\n\n\nvar   y = 2;\n```\n\nTexto   final";
        var cleaned = MarkdownCleaner.Clean(raw, new ConversionOptions { CompactWhitespace = true });

        Assert.Contains("Texto previo", cleaned);
        Assert.Contains("var   x = 1;\n\n\nvar   y = 2;", cleaned);
        Assert.Contains("Texto final", cleaned);
    }

    [Fact]
    public void MarkdownCleaner_FormatTable_DropsEmptyRowsAndColumns_WithoutHtml()
    {
        var rows = new List<IReadOnlyList<string>>
        {
            new[] { "Nombre", "", "Valor|A", "" },
            new[] { "", "", "", "" },
            new[] { "Ana", "", "10\n20", "" },
            new[] { "Luis", "", "30", "" },
        };

        var md = MarkdownCleaner.FormatTable(rows, compact: true);

        Assert.Equal("|Nombre|Valor\\|A|\n|---|---|\n|Ana|10 20|\n|Luis|30|", md);
        Assert.DoesNotContain("<br", md, StringComparison.OrdinalIgnoreCase);
    }
}
