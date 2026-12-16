using System;
using System.IO;
using System.Net;
using System.Text;
using Avalonia.Platform;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;

namespace MdViewer.Export;

/// <summary>
/// Exporta Markdown a HTML5 autónomo con el estilo GitHub (claro u oscuro).
/// </summary>
internal static class HtmlExporter
{
    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
        .UseAdvancedExtensions()
        .UseAlertBlocks()
        .Build();

    static readonly Lazy<string> Css = new(LoadCss);

    public static void Export(string markdown, string outputPath, ExportOptions options)
    {
        var title = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(options.Title) ? "Documento Markdown" : options.Title);
        var theme = options.DarkTheme ? "dark" : "light";
        var bodyHtml = Markdig.Markdown.ToHtml(markdown ?? string.Empty, Pipeline);

        var html = $$"""
            <!DOCTYPE html>
            <html lang="es" data-theme="{{theme}}">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{title}}</title>
            <style>{{Css.Value}}</style>
            </head>
            <body>
            {{bodyHtml}}
            </body>
            </html>
            """;

        File.WriteAllText(outputPath, html, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    static string LoadCss()
    {
        try
        {
            using var reader = new StreamReader(AssetLoader.Open(new Uri("avares://MdViewer/Assets/preview.css")));
            return reader.ReadToEnd();
        }
        catch
        {
            // Fallback mínimo si se ejecuta en pruebas unitarias sin plataforma gráfica de Avalonia inicializada
            return """
                :root { --bg:#ffffff; --fg:#1f2328; --muted:#59636e; --border:#d0d7de; --subtle:#f6f8fa; --code-bg:rgba(175,184,193,.2); --link:#0969da; }
                :root[data-theme="dark"] { --bg:#202020; --fg:#d1d7e0; --muted:#9198a1; --border:#3d444d; --subtle:#262626; --code-bg:rgba(110,118,129,.25); --link:#4493f8; }
                body { margin:0 auto; padding:24px 32px; max-width:980px; color:var(--fg); background:var(--bg); font:16px/1.5 sans-serif; }
                pre { padding:16px; background:var(--subtle); border-radius:6px; overflow:auto; }
                code { padding:.2em .4em; background:var(--code-bg); border-radius:4px; }
                table { border-collapse:collapse; margin-bottom:16px; }
                th, td { padding:6px 13px; border:1px solid var(--border); }
                blockquote { margin:0 0 16px; padding:0 1em; color:var(--muted); border-left:.25em solid var(--border); }
                """;
        }
    }
}
