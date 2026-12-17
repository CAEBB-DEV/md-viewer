using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace MdViewer.Views;

internal interface IWebMarkdownHost
{
    Control Control { get; }
    bool IsVisible { get; set; }
    void Navigate(Uri uri);
    void SetTheme(bool isDark);
    void SetWidth(double width);
    void SetCanSave(bool canSave);
    void SetCanReveal(bool canReveal);
    Task ScrollToAnchorAsync(string fragment);
}

/// <summary>
/// Aloja NativeWebView bajo demanda para documentos con HTML (evita cargar WebKitGTK/WebView2 al arrancar).
/// </summary>
internal sealed class WebMarkdownHost : IWebMarkdownHost
{
    readonly NativeWebView _web;
    bool _expectNavigation;

    public Control Control => _web;

    public bool IsVisible
    {
        get => _web.IsVisible;
        set => _web.IsVisible = value;
    }

    public WebMarkdownHost(Window owner, Action<Uri> openLink)
    {
        _web = new NativeWebView { IsVisible = false };
        _web.Bind(NativeWebView.BackgroundProperty, owner.GetObservable(Window.BackgroundProperty));
        _web.EnvironmentRequested += (_, e) =>
        {
            e.EnableDevTools = false;
            if (e is WindowsWebView2EnvironmentRequestedEventArgs windows)
            {
                windows.UserDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MdViewer", "WebView2");
            }
        };
        _web.NavigationStarted += (_, e) =>
        {
            if (_expectNavigation)
            {
                _expectNavigation = false;
                return;
            }
            e.Cancel = true;
            if (e.Request is { } uri) openLink(uri);
        };
        _web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.Request is { } uri) openLink(uri);
        };
    }

    public void Navigate(Uri uri)
    {
        _expectNavigation = true;
        _web.Navigate(uri);
    }

    public void SetTheme(bool isDark) =>
        _ = _web.InvokeScript($"setTheme({(isDark ? "true" : "false")})");

    public void SetWidth(double width) =>
        _ = _web.InvokeScript($"setWidth({Math.Round(width / 2) * 2})");

    public void SetCanSave(bool canSave) =>
        _ = _web.InvokeScript($"setCanSave({(canSave ? "true" : "false")})");

    public void SetCanReveal(bool canReveal) =>
        _ = _web.InvokeScript($"setCanReveal({(canReveal ? "true" : "false")})");

    public async Task ScrollToAnchorAsync(string fragment)
    {
        var id = JsonSerializer.Serialize(Uri.UnescapeDataString(fragment));
        await _web.InvokeScript($"document.getElementById({id})?.scrollIntoView()");
    }
}
