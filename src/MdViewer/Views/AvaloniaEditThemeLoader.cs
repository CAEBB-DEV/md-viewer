using System;
using Avalonia;
using Avalonia.Markup.Xaml.Styling;

namespace MdViewer.Views;

/// <summary>
/// Carga bajo demanda los estilos Fluent de AvaloniaEdit cuando se abre por primera vez el visor nativo o el editor.
/// </summary>
internal static class AvaloniaEditThemeLoader
{
    static bool _loaded;

    public static void EnsureLoaded()
    {
        if (_loaded || Application.Current is not { } app) return;
        _loaded = true;
        app.Styles.Add(new StyleInclude(new Uri("avares://MdViewer/App.axaml"))
        {
            Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml"),
        });
    }
}
