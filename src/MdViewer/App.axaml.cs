using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MdViewer.ViewModels;
using MdViewer.Views;

namespace MdViewer;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;

            // La lista del explorador y el archivo recibido se cargan después de mostrar la ventana
            // para que el primer cuadro aparezca de inmediato.
            var initialFile = desktop.Args is [var file, ..] ? file : null;
            window.Opened += (_, _) => Dispatcher.UIThread.Post(async () =>
            {
                await vm.LoadSavedExplorerAsync();
                if (initialFile is not null)
                {
                    vm.OpenExternal(initialFile);
                }
                else
                {
                    await Task.Delay(400);
                    Dispatcher.UIThread.Post(window.WarmUpNativeViewer, DispatcherPriority.ApplicationIdle);
                }
            }, DispatcherPriority.Background);

            // Archivos abiertos mientras la app ya está abierta (los envía la nueva instancia antes de cerrarse)
            SingleInstance.Listen(path => Dispatcher.UIThread.Post(() =>
            {
                if (path is not null) vm.OpenExternal(path);
                window.BringToFront();
            }));

            // macOS no pasa el archivo como argumento: Finder lo entrega con un evento de activación
            // (al abrir la app con un documento o con la app ya abierta)
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
                activatable.Activated += (_, e) =>
                {
                    if (e is not FileActivatedEventArgs files) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        foreach (var item in files.Files)
                            if (item.TryGetLocalPath() is { } path) vm.OpenExternal(path);
                        window.BringToFront();
                    }, DispatcherPriority.Background);
                };
        }

        base.OnFrameworkInitializationCompleted();
    }
}