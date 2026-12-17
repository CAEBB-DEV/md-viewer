using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Exceptions;

namespace MdViewer.Conversion;

/// <summary>
/// Convierte documentos PDF a Markdown compacto usando análisis espacial de layout (PdfPig).
/// </summary>
public static partial class PdfConverter
{
    sealed record LineInfo(
        string Text,
        double NormalizedBottom,
        double FontSize,
        bool IsBold);

    sealed record BlockInfo(List<LineInfo> Lines);

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    [GeneratedRegex(@"^(?:[-–—•·*]?\s*\d{1,4}\s*[-–—•·*]?|(?:p[aá]g(?:ina)?\.?|page)\s*\d+(?:\s*(?:de|of|/)\s*\d+)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex StandalonePageNumber();

    [GeneratedRegex(@"^(?:[•◦▪▫‣●○■□◆◇►▶❖\-–—])\s+(.*)$")]
    private static partial Regex BulletLine();

    [GeneratedRegex(@"^(\d{1,3})[.)]\s+(.*)$")]
    private static partial Regex NumberedLine();

    public static string Convert(string filePath, ConversionOptions options, List<string> warnings)
    {
        PdfDocument document;
        try
        {
            document = PdfDocument.Open(filePath);
        }
        catch (PdfDocumentEncryptedException)
        {
            throw new InvalidOperationException("El archivo PDF está protegido con contraseña o cifrado.");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"No se pudo leer el PDF: {ex.Message}", ex);
        }

        using (document)
        {
            var pages = new List<List<BlockInfo>>();
            var fontSizeSamples = new List<(double Size, int Weight)>();
            var sizeBuffer = new List<double>();

            foreach (var page in document.GetPages())
            {
                var letters = page.Letters;
                if (letters.Count == 0) continue;

                var words = NearestNeighbourWordExtractor.Instance.GetWords(letters).ToList();
                if (words.Count == 0) continue;

                var blocks = DocstrumBoundingBoxes.Instance.GetBlocks(words);
                if (blocks.Count == 0)
                {
                    blocks = RecursiveXYCut.Instance.GetBlocks(words);
                }

                IEnumerable<TextBlock> ordered = blocks.Count > 1
                    ? UnsupervisedReadingOrderDetector.Instance.Get(blocks)
                    : blocks;

                var pageHeight = Math.Max(1.0, page.Height);
                var pageBlocks = new List<BlockInfo>();

                foreach (var block in ordered)
                {
                    var lineInfos = new List<LineInfo>();
                    foreach (var textLine in block.TextLines)
                    {
                        var text = MarkdownCleaner.StripInvisibleAndNormalizeSpaces(textLine.Text).Trim();
                        if (text.Length == 0) continue;

                        var fontSize = ComputeMedianFontSize(textLine.Words, sizeBuffer);
                        var isBold = IsLineBold(textLine.Words);
                        var normY = textLine.BoundingBox.Bottom / pageHeight;

                        lineInfos.Add(new LineInfo(text, normY, fontSize, isBold));
                        if (fontSize > 0)
                        {
                            fontSizeSamples.Add((fontSize, text.Length));
                        }
                    }

                    if (lineInfos.Count > 0)
                    {
                        pageBlocks.Add(new BlockInfo(lineInfos));
                    }
                }

                if (pageBlocks.Count > 0)
                {
                    pages.Add(pageBlocks);
                }
            }

            if (pages.Count == 0)
            {
                warnings.Add("El PDF no contiene texto seleccionable (puede ser un documento escaneado o basado en imágenes).");
                return string.Empty;
            }

            var repeatedNoise = options.StripPdfNoise && pages.Count >= 2
                ? FindRepeatedMarginNoise(pages)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var bodyFontSize = ComputeWeightedMedian(fontSizeSamples);
            var sb = new StringBuilder();

            for (var p = 0; p < pages.Count; p++)
            {
                foreach (var block in pages[p])
                {
                    var keptLines = options.StripPdfNoise
                        ? block.Lines.Where(l => !IsNoiseLine(l, repeatedNoise)).ToList()
                        : block.Lines;

                    if (keptLines.Count == 0) continue;

                    foreach (var subBlock in SplitHeadingSubBlocks(keptLines, bodyFontSize, sizeBuffer))
                    {
                        var blockText = JoinBlockLines(subBlock.Lines, options.StripPdfNoise);
                        if (blockText.Length == 0) continue;

                        if (subBlock.HeadingLevel > 0)
                        {
                            sb.Append('#', subBlock.HeadingLevel).Append(' ').Append(blockText).Append("\n\n");
                            continue;
                        }

                        var formatted = FormatParagraphOrList(subBlock.Lines, options.StripPdfNoise);
                        if (formatted.Length > 0)
                        {
                            sb.Append(formatted).Append("\n\n");
                        }
                    }
                }
            }

            return sb.ToString();
        }
    }

    static HashSet<string> FindRepeatedMarginNoise(List<List<BlockInfo>> pages)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var page in pages)
        {
            var seenOnPage = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var block in page)
            {
                foreach (var line in block.Lines)
                {
                    if (line.NormalizedBottom is <= 0.12 or >= 0.88)
                    {
                        var pattern = NormalizeNoisePattern(line.Text);
                        if (pattern.Length > 0 && pattern.Length <= 120 && seenOnPage.Add(pattern))
                        {
                            counts[pattern] = counts.GetValueOrDefault(pattern) + 1;
                        }
                    }
                }
            }
        }

        var threshold = Math.Max(2, (int)Math.Ceiling(pages.Count * 0.4));
        return counts
            .Where(kv => kv.Value >= threshold)
            .Select(kv => kv.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    static bool IsNoiseLine(LineInfo line, HashSet<string> repeatedNoise)
    {
        if (line.NormalizedBottom is > 0.12 and < 0.88) return false;
        if (StandalonePageNumber().IsMatch(line.Text)) return true;
        return repeatedNoise.Contains(NormalizeNoisePattern(line.Text));
    }

    static string NormalizeNoisePattern(string text) =>
        Digits().Replace(text.Trim(), "#");

    static IEnumerable<(List<LineInfo> Lines, int HeadingLevel)> SplitHeadingSubBlocks(
        List<LineInfo> lines,
        double bodyFontSize,
        List<double> sizeBuffer)
    {
        var wholeText = JoinBlockLines(lines, dehyphenate: true);
        var wholeAllBold = lines.All(l => l.IsBold);
        var wholeHeading = DetectHeadingLevel(lines, wholeText, bodyFontSize, wholeAllBold, sizeBuffer);
        if (wholeHeading > 0)
        {
            yield return (lines, wholeHeading);
            yield break;
        }

        if (lines.Count == 1)
        {
            yield return (lines, 0);
            yield break;
        }

        // Si un bloque mezcla líneas de título (fuente mayor) seguidas de cuerpo, sepáralas
        var bodyBuffer = new List<LineInfo>();
        foreach (var line in lines)
        {
            var singleLevel = DetectHeadingLevel(1, line.FontSize, line.Text, bodyFontSize, line.IsBold);
            if (singleLevel > 0)
            {
                if (bodyBuffer.Count > 0)
                {
                    yield return (bodyBuffer, 0);
                    bodyBuffer = [];
                }
                yield return ([line], singleLevel);
            }
            else
            {
                bodyBuffer.Add(line);
            }
        }

        if (bodyBuffer.Count > 0)
        {
            yield return (bodyBuffer, 0);
        }
    }

    static int DetectHeadingLevel(
        List<LineInfo> lines,
        string joinedText,
        double bodyFontSize,
        bool allBold,
        List<double> sizeBuffer)
    {
        sizeBuffer.Clear();
        foreach (var l in lines)
        {
            if (l.FontSize > 0) sizeBuffer.Add(l.FontSize);
        }
        return DetectHeadingLevel(lines.Count, Median(sizeBuffer), joinedText, bodyFontSize, allBold);
    }

    static int DetectHeadingLevel(int lineCount, double lineSize, string joinedText, double bodyFontSize, bool allBold)
    {
        if (bodyFontSize <= 0 || lineCount > 2 || joinedText.Length > 140 || lineSize <= 0) return 0;
        if (joinedText.EndsWith('.') || joinedText.EndsWith(',') || joinedText.EndsWith(';')) return 0;
        if (BulletLine().IsMatch(joinedText) || NumberedLine().IsMatch(joinedText)) return 0;

        var ratio = lineSize / bodyFontSize;
        if (ratio >= 1.45) return 1;
        if (ratio >= 1.22) return 2;
        if (ratio >= 1.10 || (allBold && lineCount == 1 && ratio >= 1.02 && joinedText.Length <= 90)) return 3;
        return 0;
    }

    static string FormatParagraphOrList(List<LineInfo> lines, bool mergeWrappedLines)
    {
        var sb = new StringBuilder();
        var current = new StringBuilder();
        var inList = false;

        foreach (var line in lines)
        {
            var text = line.Text;
            var bulletMatch = BulletLine().Match(text);
            if (bulletMatch.Success)
            {
                FlushCurrent(sb, current, isListLine: inList);
                inList = true;
                current.Append("- ").Append(bulletMatch.Groups[1].Value.Trim());
                continue;
            }

            var numMatch = NumberedLine().Match(text);
            if (numMatch.Success)
            {
                FlushCurrent(sb, current, isListLine: inList);
                inList = true;
                current.Append(numMatch.Groups[1].Value).Append(". ").Append(numMatch.Groups[2].Value.Trim());
            }
            else if (current.Length == 0)
            {
                current.Append(text);
            }
            else if (mergeWrappedLines)
            {
                AppendMergedLine(current, text);
            }
            else
            {
                sb.Append(current).Append('\n');
                current.Clear();
                current.Append(text);
            }
        }

        FlushCurrent(sb, current, isListLine: inList);
        return sb.ToString().TrimEnd('\n');
    }

    static void FlushCurrent(StringBuilder sb, StringBuilder current, bool isListLine)
    {
        if (current.Length == 0) return;
        if (sb.Length > 0) sb.Append(isListLine ? '\n' : ' ');
        sb.Append(current);
        current.Clear();
    }

    static string JoinBlockLines(List<LineInfo> lines, bool dehyphenate)
    {
        var sb = new StringBuilder();
        foreach (var line in lines)
        {
            if (sb.Length == 0)
            {
                sb.Append(line.Text);
            }
            else if (dehyphenate)
            {
                AppendMergedLine(sb, line.Text);
            }
            else
            {
                sb.Append(' ').Append(line.Text);
            }
        }
        return sb.ToString().Trim();
    }

    static void AppendMergedLine(StringBuilder sb, string nextLine)
    {
        if (sb.Length >= 2 &&
            sb[^1] == '-' &&
            char.IsLetter(sb[^2]) &&
            nextLine.Length > 0 &&
            char.IsLower(nextLine[0]))
        {
            sb.Length -= 1;
            sb.Append(nextLine);
        }
        else
        {
            sb.Append(' ').Append(nextLine);
        }
    }

    static double ComputeMedianFontSize(IReadOnlyList<Word> words, List<double> sizes)
    {
        sizes.Clear();
        foreach (var word in words)
        {
            foreach (var letter in word.Letters)
            {
                var size = letter.PointSize > 0 ? letter.PointSize : letter.FontSize;
                if (size > 0) sizes.Add(size);
            }
        }
        return Median(sizes);
    }

    static bool IsLineBold(IReadOnlyList<Word> words)
    {
        var boldCount = 0;
        var total = 0;
        foreach (var word in words)
        {
            foreach (var l in word.Letters)
            {
                if (char.IsWhiteSpace(l.Value[0])) continue;
                total++;
                var font = l.FontName;
                if (!string.IsNullOrEmpty(font) &&
                    (font.Contains("Bold", StringComparison.OrdinalIgnoreCase) ||
                     font.Contains("Black", StringComparison.OrdinalIgnoreCase) ||
                     font.Contains("Heavy", StringComparison.OrdinalIgnoreCase) ||
                     font.Contains("Demi", StringComparison.OrdinalIgnoreCase) ||
                     font.Contains("Semibold", StringComparison.OrdinalIgnoreCase)))
                {
                    boldCount++;
                }
            }
        }
        return total > 0 && boldCount * 2 >= total;
    }

    static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        var mid = values.Count / 2;
        return values.Count % 2 == 0 ? (values[mid - 1] + values[mid]) / 2.0 : values[mid];
    }

    static double ComputeWeightedMedian(List<(double Size, int Weight)> samples)
    {
        if (samples.Count == 0) return 12.0;
        samples.Sort((a, b) => a.Size.CompareTo(b.Size));
        var totalWeight = samples.Sum(s => (long)s.Weight);
        long acc = 0;
        foreach (var (size, weight) in samples)
        {
            acc += weight;
            if (acc * 2 >= totalWeight) return size;
        }
        return samples[^1].Size;
    }
}
