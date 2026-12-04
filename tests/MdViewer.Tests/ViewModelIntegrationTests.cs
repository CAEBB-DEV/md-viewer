using System.IO;
using System.Threading.Tasks;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using MdViewer.ViewModels;
using Xunit;

namespace MdViewer.Tests;

public sealed class ViewModelIntegrationTests
{
    [Fact]
    public void MainViewModel_OpenGeneratedDocument_SetsDirtyAndUpdatesTokenSummary()
    {
        var vm = new MainViewModel();
        vm.OpenGeneratedDocument("informe.pdf", "# Título\n\nContenido optimizado para IA.");

        Assert.Equal("informe.md", vm.FileName);
        Assert.True(vm.IsDirty);
        Assert.False(vm.IsEditing);
        Assert.True(vm.IsViewing);
        Assert.Contains("tokens", vm.TokenSummary);
        Assert.Contains("caracteres", vm.TokenSummary);
        Assert.Contains(vm.Files, f => f.Name == "informe.md" && f.IsUntitled);
    }

    [Fact]
    public async Task ConvertViewModel_ConvertsFilesAndBuildsCombinedMarkdown()
    {
        using var tmp = new TempDir();
        var docx1 = tmp.FilePath("uno.docx");
        var docx2 = tmp.FilePath("dos.docx");
        CreateSimpleDocx(docx1, "Primer documento.");
        CreateSimpleDocx(docx2, "Segundo documento.");

        var vm = new ConvertViewModel
        {
            OpenInViewerOnly = true,
            OpenWhenDone = false,
        };

        var added = vm.AddPaths([docx1, docx2, docx1]);
        Assert.Equal(2, added);
        Assert.True(vm.CanConvert);

        await vm.ConvertAllCommand.ExecuteAsync(null);

        Assert.True(vm.HasConvertedItems);
        Assert.All(vm.Items, i => Assert.Equal(ConvertFileStatus.Done, i.Status));
        Assert.All(vm.Items, i => Assert.Null(i.OutputPath));

        var combined = vm.BuildCombinedMarkdown();
        Assert.Contains("# uno.docx", combined);
        Assert.Contains("Primer documento.", combined);
        Assert.Contains("# dos.docx", combined);
        Assert.Contains("Segundo documento.", combined);
    }

    static void CreateSimpleDocx(string path, string text)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document(new Body(new Paragraph(new Run(new Text(text)))));
    }
}
