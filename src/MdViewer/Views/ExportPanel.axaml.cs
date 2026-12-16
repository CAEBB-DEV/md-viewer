using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MdViewer.ViewModels;

namespace MdViewer.Views;

public partial class ExportPanel : UserControl
{
    public ExportPanel()
    {
        InitializeComponent();
    }

    MainViewModel? Vm => DataContext as MainViewModel;

    void CloseExportClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && !vm.Exporter.IsExporting) vm.IsExportOpen = false;
    }

    async void PickOutputFolderClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        IStorageFolder? startFolder = null;
        if (!string.IsNullOrWhiteSpace(vm.Exporter.OutputDirectory) && Directory.Exists(vm.Exporter.OutputDirectory))
        {
            startFolder = await storage.TryGetFolderFromPathAsync(vm.Exporter.OutputDirectory);
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Seleccionar carpeta de destino",
            AllowMultiple = false,
            SuggestedStartLocation = startFolder,
        });

        if (folders is [{ } folder] && folder.TryGetLocalPath() is { } localPath)
        {
            vm.Exporter.OutputDirectory = localPath;
        }
    }

    async void ExportClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { HasDocument: true } vm) return;

        var content = vm.GetActiveContent();
        var title = string.IsNullOrWhiteSpace(vm.Exporter.OutputFileName)
            ? Path.GetFileNameWithoutExtension(vm.FileName)
            : vm.Exporter.OutputFileName.Trim();

        var ok = await vm.Exporter.ExportAsync(content, title);
        if (!ok) return;

        if (vm.Exporter.OpenAfterExport
            && vm.Exporter.LastExportedPath is { } path
            && File.Exists(path)
            && TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
        {
            await launcher.LaunchFileInfoAsync(new FileInfo(path));
        }

        vm.IsExportOpen = false;
    }
}
