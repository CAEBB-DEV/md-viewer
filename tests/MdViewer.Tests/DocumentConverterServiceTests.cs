using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MdViewer.Conversion;
using Xunit;

namespace MdViewer.Tests;

public sealed class DocumentConverterServiceTests
{
    [Fact]
    public void IsSupported_RecognizesAllSupportedFormatsCaseInsensitively()
    {
        foreach (var ext in new[]
        {
            ".pdf", ".doc", ".docx", ".rtf", ".odt",
            ".ppt", ".pptx", ".pps", ".ppsx", ".odp",
            ".xls", ".xlsx", ".xlsm", ".csv", ".ods",
            ".html", ".htm", ".json", ".xml",
            ".PDF", ".Docx", ".JSON",
        })
        {
            Assert.True(DocumentConverterService.IsSupported("archivo" + ext));
        }

        Assert.False(DocumentConverterService.IsSupported("archivo.md"));
        Assert.False(DocumentConverterService.IsSupported("archivo.txt"));
        Assert.False(DocumentConverterService.IsSupported("archivo.pages"));
        Assert.False(DocumentConverterService.IsSupported("archivo.pdfa"));
        Assert.False(DocumentConverterService.IsSupported(null));
    }

    [Fact]
    public void EnumerateSupportedFiles_SkipsHiddenDirsAndOfficeTempFiles()
    {
        using var tmp = new TempDir();
        File.WriteAllText(tmp.FilePath("a.pdf"), "1");
        File.WriteAllText(tmp.FilePath("~$temp.docx"), "ignore");
        File.WriteAllText(tmp.FilePath("nota.md"), "ignore");
        Directory.CreateDirectory(tmp.FilePath(".git"));
        File.WriteAllText(Path.Combine(tmp.FilePath(".git"), "hidden.pdf"), "ignore");
        Directory.CreateDirectory(tmp.FilePath("sub"));
        File.WriteAllText(Path.Combine(tmp.FilePath("sub"), "b.xlsx"), "2");

        var found = DocumentConverterService.EnumerateSupportedFiles(tmp.Path).Select(Path.GetFileName).OrderBy(x => x).ToList();
        Assert.Equal(["a.pdf", "b.xlsx"], found);
    }

    [Fact]
    public async Task ConvertAsync_ProducesValidResultWithoutWarnings()
    {
        using var tmp = new TempDir();
        var path = tmp.FilePath("guia.docx");
        using (var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new Run(new Text("Contenido conciso para IA.")))));
        }

        var result = await DocumentConverterService.ConvertAsync(path);

        Assert.Equal(Path.GetFullPath(path), result.SourcePath);
        Assert.Equal("Contenido conciso para IA.", result.Markdown);
        Assert.Empty(result.Warnings);
    }
}
