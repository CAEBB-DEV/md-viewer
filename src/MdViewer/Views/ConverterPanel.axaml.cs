using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MdViewer.ViewModels;

namespace MdViewer.Views;

public partial class ConverterPanel : UserControl
{
    public ConverterPanel()
    {
        InitializeComponent();
    }

    MainViewModel? Vm => DataContext as MainViewModel;

    void CloseConverterClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && !vm.Converter.IsConverting) vm.IsConverterOpen = false;
    }

    void CancelConvertClick(object? sender, RoutedEventArgs e) => Vm?.Converter.CancelConversion();

    async void PickConvertFilesClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Seleccionar documentos para importar a Markdown",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("Documentos compatibles")
                {
                    Patterns =
                    [
                        "*.pdf",
                        "*.doc", "*.docx", "*.rtf", "*.odt",
                        "*.ppt", "*.pptx", "*.pps", "*.ppsx", "*.odp",
                        "*.xls", "*.xlsx", "*.xlsm", "*.csv", "*.ods",
                        "*.html", "*.htm", "*.json", "*.xml",
                    ]
                },
                new FilePickerFileType("PDF") { Patterns = ["*.pdf"] },
                new FilePickerFileType("Word y texto") { Patterns = ["*.doc", "*.docx", "*.rtf", "*.odt"] },
                new FilePickerFileType("Presentaciones") { Patterns = ["*.ppt", "*.pptx", "*.pps", "*.ppsx", "*.odp"] },
                new FilePickerFileType("Hojas de cálculo y CSV") { Patterns = ["*.xls", "*.xlsx", "*.xlsm", "*.csv", "*.ods"] },
                new FilePickerFileType("Web y datos estructurados") { Patterns = ["*.html", "*.htm", "*.json", "*.xml"] },
            ],
        });

        await vm.Converter.AddPathsAsync(files.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    async void PickConvertFolderClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Seleccionar carpeta con documentos",
            AllowMultiple = true,
        });

        await vm.Converter.AddPathsAsync(folders.Select(f => f.TryGetLocalPath()).OfType<string>());
    }
}
