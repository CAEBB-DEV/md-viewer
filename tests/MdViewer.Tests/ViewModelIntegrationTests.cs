using System;
using System.Diagnostics;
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
    public void MainViewModel_IsConverterOpen_KeepsMainContentVisibleAndTogglesWithExport()
    {
        var vm = new MainViewModel();
        Assert.Empty(vm.Files);
        Assert.Empty(vm.Folders);
        Assert.True(vm.ShowEmptyState);
        Assert.False(vm.ShowNativeViewer);
        Assert.False(vm.ShowEditor);

        vm.IsConverterOpen = true;
        Assert.Equal("MD Viewer", vm.Title);
        Assert.True(vm.ShowEmptyState);
        Assert.False(vm.IsExportOpen);

        vm.OpenGeneratedDocument("nota.md", "# Contenido");
        Assert.True(vm.ShowNativeViewer);
        Assert.True(vm.IsViewing);

        vm.IsConverterOpen = true;
        Assert.True(vm.ShowNativeViewer);
        Assert.True(vm.IsViewing);
        Assert.Equal("nota • - MD Viewer", vm.Title);

        vm.IsExportOpen = true;
        Assert.True(vm.IsExportOpen);
        Assert.False(vm.IsConverterOpen);

        vm.IsConverterOpen = true;
        Assert.True(vm.IsConverterOpen);
        Assert.False(vm.IsExportOpen);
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

    [Fact]
    public void FsNode_DisplayName_HidesMdExtensionForFilesOnly()
    {
        var file = new FsNode("Manual.md", "/tmp/Manual.md", isFolder: false);
        Assert.Equal("Manual.md", file.Name);
        Assert.Equal("Manual", file.DisplayName);

        var upperFile = new FsNode("NOTAS.MD", "/tmp/NOTAS.MD", isFolder: false);
        Assert.Equal("NOTAS", upperFile.DisplayName);

        var folder = new FsNode("docs.md", "/tmp/docs.md", isFolder: true);
        Assert.Equal("docs.md", folder.DisplayName);

        var untitled = FsNode.Untitled("Sin título-1.md");
        Assert.Equal("Sin título-1", untitled.DisplayName);

        untitled.AssignPath("/tmp/guardado.md");
        Assert.Equal("guardado.md", untitled.Name);
        Assert.Equal("guardado", untitled.DisplayName);
    }

    [Fact]
    public void MainViewModel_Load_SkipsDiskReadWhenFileUnchangedAndReloadsOnChange()
    {
        using var tmp = new TempDir();
        var file1 = tmp.FilePath("uno.md");
        var file2 = tmp.FilePath("dos.md");
        File.WriteAllText(file1, "# Uno\n\nTexto original.");
        File.WriteAllText(file2, "# Dos\n\nOtro texto.");

        var vm = new MainViewModel();
        vm.OpenFiles([file1, file2]);
        var node1 = vm.Files.First(f => f.FullPath == file1);
        var node2 = vm.Files.First(f => f.FullPath == file2);

        // Volver a node1 sin cambios en disco reutiliza el mismo string en memoria (sin File.ReadAllText)
        vm.SelectedFile = node1;
        var cachedText = node1.Content;
        vm.SelectedFile = node2;
        vm.SelectedFile = node1;
        Assert.Same(cachedText, node1.Content);

        // Si cambia en disco (contenido distinto y timestamp posterior), lo recarga al seleccionar
        vm.SelectedFile = node2;
        File.WriteAllText(file1, "# Uno\n\nActualizado desde fuera.");
        File.SetLastWriteTimeUtc(file1, System.DateTime.UtcNow.AddSeconds(5));
        vm.SelectedFile = node1;

        Assert.Equal("# Uno\n\nActualizado desde fuera.", vm.Markdown);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public void MarkdownHtml_ContainsHtml_FastPathAndAccuracy()
    {
        Assert.False(MarkdownHtml.ContainsHtml("Texto plano sin corchetes."));
        Assert.False(MarkdownHtml.ContainsHtml("Si a < b entonces <https://ejemplo.com>."));
        Assert.False(MarkdownHtml.ContainsHtml("```html\n<div class=\"x\">hola</div>\n```\nY código `<span/>` en línea."));
        Assert.False(MarkdownHtml.ContainsHtml("```md\n<div>cerca sin cerrar\n"));
        Assert.False(MarkdownHtml.ContainsHtml("Código ``con `<tag>` adentro`` en línea."));
        Assert.True(MarkdownHtml.ContainsHtml("<p align=\"center\">Hola</p>"));
        Assert.True(MarkdownHtml.ContainsHtml("```md\n<div>bloque</div>\n```\nLuego <br/> real."));
        Assert.True(MarkdownHtml.ContainsHtml("Texto\n\n<!-- comentario -->\n"));
    }

    [Fact]
    public async Task ConvertViewModel_AddPathsAsync_DeduplicatesAndEnumeratesInBackground()
    {
        using var tmp = new TempDir();
        var sub = Path.Combine(tmp.Path, "sub");
        Directory.CreateDirectory(sub);
        var json1 = Path.Combine(sub, "datos.json");
        var html2 = Path.Combine(tmp.Path, "pagina.html");
        File.WriteAllText(json1, "{\"a\":1}");
        File.WriteAllText(html2, "<p>Hola</p>");

        var vm = new ConvertViewModel();
        var added = await vm.AddPathsAsync([tmp.Path, json1, html2]);

        Assert.Equal(2, added);
        Assert.Equal(2, vm.Items.Count);
        Assert.True(vm.CanConvert);

        var addedAgain = await vm.AddPathsAsync([json1]);
        Assert.Equal(0, addedAgain);
        Assert.Equal(2, vm.Items.Count);
    }

    [Fact]
    public void MainViewModel_DeferredEditorSync_MarksDirtyAndReadsContentOnDemand()
    {
        var vm = new MainViewModel();
        vm.NewDocument();
        var node = vm.ActiveNode!;
        var liveEditorBuffer = "# Título inicial";
        vm.ReadEditorText = n => n == node ? liveEditorBuffer : null;

        vm.MarkNodeDirty(node);
        Assert.True(vm.IsDirty);
        Assert.Equal("", vm.Markdown); // aún en modo edición

        liveEditorBuffer = "# Editado diferido";
        Assert.Equal("# Editado diferido", vm.GetActiveContent());

        vm.IsEditing = false;
        Assert.Equal("# Editado diferido", vm.Markdown);
    }

    [Fact]
    public void MainWindow_ComputeTitleBarLayout_ReservesCaptionAreaAndSeparatorProperly()
    {
        var desktopExtended = Views.MainWindow.ComputeTitleBarLayout(
            isExtended: true,
            isMacOs: false,
            isFullScreen: false,
            decorationMargin: new Avalonia.Thickness(0, 44, 135, 0),
            captionButtonWidth: 45);
        Assert.Equal((0d, 135d, true), desktopExtended);

        var notExtended = Views.MainWindow.ComputeTitleBarLayout(
            isExtended: false,
            isMacOs: false,
            isFullScreen: false,
            decorationMargin: default,
            captionButtonWidth: 45);
        Assert.Equal((0d, 0d, false), notExtended);

        var macWindowed = Views.MainWindow.ComputeTitleBarLayout(
            isExtended: true,
            isMacOs: true,
            isFullScreen: false,
            decorationMargin: new Avalonia.Thickness(78, 44, 0, 0),
            captionButtonWidth: 45);
        Assert.Equal((78d, 0d, false), macWindowed);

        var macFullScreen = Views.MainWindow.ComputeTitleBarLayout(
            isExtended: true,
            isMacOs: true,
            isFullScreen: true,
            decorationMargin: default,
            captionButtonWidth: 45);
        Assert.Equal((0d, 0d, false), macFullScreen);
    }

    [Fact]
    public async Task MainViewModel_Error_AutoDismissesAfterDelayAndResetsOnNewError()
    {
        var vm = new MainViewModel { ErrorAutoDismissDelay = System.TimeSpan.FromMilliseconds(80) };

        vm.Error = "Primer aviso";
        await Task.Delay(45);
        vm.Error = "Segundo aviso";
        await Task.Delay(50);

        // El temporizador del primer aviso fue cancelado: el segundo sigue visible
        Assert.Equal("Segundo aviso", vm.Error);

        await Task.Delay(70);
        Assert.Null(vm.Error);
    }

    [Fact]
    public void MainViewModel_IsRightPanelOpen_TracksImportAndExport()
    {
        var vm = new MainViewModel();
        Assert.False(vm.IsRightPanelOpen);

        vm.IsConverterOpen = true;
        Assert.True(vm.IsRightPanelOpen);

        vm.OpenGeneratedDocument("nota.md", "# Hola");
        vm.IsExportOpen = true;
        Assert.True(vm.IsRightPanelOpen);
        Assert.False(vm.IsConverterOpen);

        vm.IsExportOpen = false;
        Assert.False(vm.IsRightPanelOpen);
    }

    [Fact]
    public async Task MainViewModel_DocumentActionVisibility_FollowsDocumentAndDirtyLifecycle()
    {
        using var tmp = new TempDir();
        var file = tmp.FilePath("doc.md");
        File.WriteAllText(file, "# Inicial");

        var vm = new MainViewModel();
        Assert.False(vm.HasDocument);
        Assert.False(vm.CanSave);

        // Archivo abierto sin cambios: se ve Editar y Cerrar, pero Guardar permanece oculto
        vm.OpenFiles([file]);
        Assert.True(vm.HasDocument);
        Assert.False(vm.CanSave);

        // Al editar en memoria: Guardar se vuelve visible
        vm.IsEditing = true;
        vm.NotifyNodeEdited(vm.ActiveNode!, "# Modificado");
        Assert.True(vm.CanSave);

        // Al guardar en disco: Guardar vuelve a ocultarse
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.IsDirty);
        Assert.False(vm.CanSave);
        Assert.Equal("# Modificado", File.ReadAllText(file));

        // Documento nuevo sin ruta en disco: Guardar siempre visible aunque aún no tenga cambios
        vm.NewDocument();
        Assert.True(vm.HasDocument);
        Assert.True(vm.CanSave);

        // Al cerrar el nuevo, regresa al archivo abierto vecino (Editar/Cerrar siguen visibles, Guardar oculto)
        await vm.CloseViewCommand.ExecuteAsync(null);
        Assert.True(vm.HasDocument);
        Assert.False(vm.CanSave);

        // Al cerrar el último documento, todas las acciones del documento se ocultan
        await vm.CloseViewCommand.ExecuteAsync(null);
        Assert.False(vm.HasDocument);
        Assert.False(vm.CanSave);
    }

    [Fact]
    public async Task MainViewModel_Title_HidesMdExtensionAndAppendsAppName()
    {
        using var tmp = new TempDir();
        var lower = tmp.FilePath("Manual.md");
        var upper = tmp.FilePath("NOTAS.MD");
        File.WriteAllText(lower, "# Manual");
        File.WriteAllText(upper, "# Notas");

        using var vm = new MainViewModel();
        Assert.Equal("MD Viewer", vm.Title);

        vm.OpenFiles([lower]);
        Assert.Equal("Manual - MD Viewer", vm.Title);

        vm.MarkNodeDirty(vm.ActiveNode!);
        Assert.Equal("Manual • - MD Viewer", vm.Title);

        vm.NotifyNodeEdited(vm.ActiveNode!, "# Manual editado");
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Manual - MD Viewer", vm.Title);

        vm.OpenFiles([upper]);
        Assert.Equal("NOTAS - MD Viewer", vm.Title);

        await vm.CloseViewCommand.ExecuteAsync(null);
        await vm.CloseViewCommand.ExecuteAsync(null);
        Assert.Equal("MD Viewer", vm.Title);
    }

    [Fact]
    public async Task MainViewModel_LiveReload_UpdatesContentOnExternalInPlaceAndAtomicWrites()
    {
        using var tmp = new TempDir();
        var file = tmp.FilePath("vivo.md");
        File.WriteAllText(file, "# Versión 1");

        using var vm = new MainViewModel { ExternalReloadDebounceDelay = TimeSpan.FromMilliseconds(40) };
        string? reloadedText = null;
        vm.ExternalContentReloaded = (_, text) => reloadedText = text;
        vm.OpenFiles([file]);

        // 1. Edición directa en el mismo archivo
        await Task.Delay(50);
        File.WriteAllText(file, "# Versión 2 desde fuera");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(2));

        await WaitUntilAsync(() => vm.Markdown == "# Versión 2 desde fuera");
        Assert.Equal("# Versión 2 desde fuera", reloadedText);
        Assert.False(vm.IsDirty);

        // 2. Guardado atómico (archivo temporal + File.Move con sobrescritura)
        var staging = tmp.FilePath("vivo.md.tmp");
        File.WriteAllText(staging, "# Versión 3 atómica");
        File.SetLastWriteTimeUtc(staging, DateTime.UtcNow.AddSeconds(4));
        File.Move(staging, file, overwrite: true);

        await WaitUntilAsync(() => vm.Markdown == "# Versión 3 atómica");
        Assert.Equal("# Versión 3 atómica", reloadedText);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task MainViewModel_LiveReload_PreservesUnsavedEditsAndShowsNotice()
    {
        using var tmp = new TempDir();
        var file = tmp.FilePath("conflicto.md");
        File.WriteAllText(file, "# Inicial");

        using var vm = new MainViewModel { ExternalReloadDebounceDelay = TimeSpan.FromMilliseconds(40) };
        vm.OpenFiles([file]);
        vm.IsEditing = true;
        vm.NotifyNodeEdited(vm.ActiveNode!, "# Mi edición local");

        await Task.Delay(50);
        File.WriteAllText(file, "# Edición externa");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(2));

        await WaitUntilAsync(() => !string.IsNullOrEmpty(vm.Error));
        Assert.Equal("# Mi edición local", vm.ActiveNode!.Content);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task MainViewModel_LiveReload_IgnoresSelfSaveAndStopsWhenClosed()
    {
        using var tmp = new TempDir();
        var file = tmp.FilePath("propio.md");
        File.WriteAllText(file, "# Original");

        using var vm = new MainViewModel { ExternalReloadDebounceDelay = TimeSpan.FromMilliseconds(40) };
        var reloadCount = 0;
        vm.ExternalContentReloaded = (_, _) => reloadCount++;
        vm.OpenFiles([file]);

        vm.IsEditing = true;
        vm.NotifyNodeEdited(vm.ActiveNode!, "# Guardado interno");
        vm.IsEditing = false;
        await vm.SaveCommand.ExecuteAsync(null);

        await Task.Delay(250);
        Assert.Equal(0, reloadCount);
        Assert.Equal("# Guardado interno", vm.Markdown);

        await vm.CloseViewCommand.ExecuteAsync(null);
        Assert.False(vm.HasDocument);

        File.WriteAllText(file, "# Cambio después de cerrar");
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(2));
        await Task.Delay(250);

        Assert.Equal("", vm.Markdown);
        Assert.Null(vm.Error);
    }

    static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds >= timeoutMs)
            {
                Assert.True(condition(), $"La condición no se cumplió antes de {timeoutMs} ms.");
            }
            await Task.Delay(20);
        }
    }

    static void CreateSimpleDocx(string path, string text)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document(new Body(new Paragraph(new Run(new Text(text)))));
    }
}
