using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MdViewer.ViewModels;

namespace MdViewer.Views;

public partial class ConvertWindow : Window
{
    public ConvertWindow()
    {
        InitializeComponent();

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !Vm.IsConverting)
            {
                Close();
            }
        };
    }

    ConvertViewModel Vm => (ConvertViewModel)DataContext!;

    void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    void OnDrop(object? sender, DragEventArgs e)
    {
        if (Vm.IsConverting || !e.DataTransfer.Contains(DataFormat.File)) return;
        var files = e.DataTransfer.TryGetFiles();
        if (files is null) return;

        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>();
        Vm.AddPaths(paths);
    }

    async void AddFilesClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Seleccionar documentos para convertir a Markdown",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Documentos compatibles")
                {
                    Patterns = ["*.pdf", "*.doc", "*.docx", "*.ppt", "*.pptx", "*.xls", "*.xlsx"]
                },
                new FilePickerFileType("PDF") { Patterns = ["*.pdf"] },
                new FilePickerFileType("Word") { Patterns = ["*.doc", "*.docx"] },
                new FilePickerFileType("PowerPoint") { Patterns = ["*.ppt", "*.pptx"] },
                new FilePickerFileType("Excel") { Patterns = ["*.xls", "*.xlsx"] },
            ],
        });

        Vm.AddPaths(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    async void AddFolderClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Seleccionar carpeta con documentos",
            AllowMultiple = true,
        });

        Vm.AddPaths(folders.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    async void PickOutputFolderClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Seleccionar carpeta de destino",
            AllowMultiple = false,
        });

        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            Vm.CustomOutputFolder = path;
        }
    }

    async void CopyItemClick(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null || sender is not Button { Tag: ConvertFileItem item } button) return;
        if (string.IsNullOrEmpty(item.Markdown)) return;

        await Clipboard.SetTextAsync(item.Markdown);
        button.Content = "¡Copiado!";
        await Task.Delay(1200);
        button.Content = "Copiar";
    }

    async void CopyAllClick(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is null) return;
        var text = Vm.BuildCombinedMarkdown();
        if (string.IsNullOrEmpty(text)) return;

        await Clipboard.SetTextAsync(text);
        Vm.CopiedAllNotice = true;
        await Task.Delay(1500);
        Vm.CopiedAllNotice = false;
    }

    void CancelOrCloseClick(object? sender, RoutedEventArgs e)
    {
        if (Vm.IsConverting)
        {
            Vm.CancelConversion();
        }
        else
        {
            Close();
        }
    }
}
