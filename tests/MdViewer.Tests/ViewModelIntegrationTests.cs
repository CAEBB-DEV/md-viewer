using System.IO;
using System.Linq;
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
    public void MainViewModel_IsConverterOpen_HidesViewerEmptyStateAndEditor()
    {
        var vm = new MainViewModel();
        Assert.Empty(vm.Files);
        Assert.Empty(vm.Folders);
        Assert.True(vm.ShowEmptyState);
        Assert.False(vm.ShowNativeViewer);
        Assert.False(vm.ShowEditor);

        vm.IsConverterOpen = true;
        Assert.Equal("Convertir a Markdown", vm.Title);
        Assert.False(vm.ShowEmptyState);
        Assert.False(vm.ShowNativeViewer);
        Assert.False(vm.ShowWebViewer);
        Assert.False(vm.ShowEditor);
        Assert.False(vm.IsViewing);

        vm.IsConverterOpen = false;
        Assert.True(vm.ShowEmptyState);
        Assert.Equal("MD Viewer", vm.Title);
    }

    [Fact]
    public async Task MainViewModel_InlineConverter_ConvertsInMemoryAndOpensDirectlyInMainPanel()
    {
        using var tmp = new TempDir();
        var docx1 = tmp.FilePath("uno.docx");
        var docx2 = tmp.FilePath("dos.docx");
        CreateSimpleDocx(docx1, "Primer documento.");
        CreateSimpleDocx(docx2, "Segundo documento.");

        var vm = new MainViewModel { IsConverterOpen = true };
        var added = vm.Converter.AddPaths([docx1, docx2, docx1]);

        Assert.Equal(2, added);
        Assert.True(vm.Converter.CanConvert);

        await vm.Converter.ConvertAllCommand.ExecuteAsync(null);

        // No escribe ningún .md al disco ni pide destino
        Assert.False(File.Exists(tmp.FilePath("uno.md")));
        Assert.False(File.Exists(tmp.FilePath("dos.md")));

        // Cierra el panel conversor, limpia la cola y abre ambos documentos listos para editar o guardar
        Assert.False(vm.IsConverterOpen);
        Assert.Empty(vm.Converter.Items);
        Assert.Equal(2, vm.Files.Count);
        Assert.Contains(vm.Files, f => f.Name == "uno.md" && f.IsUntitled && f.IsDirty);
        Assert.Contains(vm.Files, f => f.Name == "dos.md" && f.IsUntitled && f.IsDirty);

        Assert.Equal("dos.md", vm.FileName);
        Assert.Equal("Segundo documento.", vm.Markdown);
        Assert.True(vm.IsViewing);
        Assert.True(vm.IsDirty);
        Assert.True(vm.CanSave);
        Assert.Contains("caracteres", vm.CharacterSummary);
        Assert.DoesNotContain("tokens", vm.CharacterSummary);

        // El usuario puede pasar directo a editar y reflejar cambios sin depender de AvaloniaEdit en ViewModels
        vm.IsEditing = true;
        Assert.True(vm.ShowEditor);
        Assert.False(vm.IsViewing);

        vm.NotifyNodeEdited(vm.ActiveNode!, "Editado por el usuario.");
        vm.IsEditing = false;
        Assert.Equal("Editado por el usuario.", vm.Markdown);
        Assert.False(vm.UsesHtml);
    }

    [Fact]
    public async Task MainViewModel_InlineConverter_KeepsPanelOpenWhenAllFilesFail()
    {
        using var tmp = new TempDir();
        var badDoc = tmp.FilePath("corrupto.doc");
        File.WriteAllBytes(badDoc, [0x01, 0x02, 0x03, 0x04]);

        var vm = new MainViewModel { IsConverterOpen = true };
        vm.Converter.AddPaths([badDoc]);

        await vm.Converter.ConvertAllCommand.ExecuteAsync(null);

        Assert.True(vm.IsConverterOpen);
        Assert.Single(vm.Converter.Items);
        Assert.True(vm.Converter.Items[0].IsError);
        Assert.False(string.IsNullOrWhiteSpace(vm.Error));
    }

    static void CreateSimpleDocx(string path, string text)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document(new Body(new Paragraph(new Run(new Text(text)))));
    }
}
