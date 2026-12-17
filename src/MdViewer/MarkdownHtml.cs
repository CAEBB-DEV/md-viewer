using System;
using System.IO;
using System.Threading;
using Avalonia.Platform;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;

namespace MdViewer;

/// <summary>
/// Visor web para documentos con HTML: los convierte con Markdig (dialecto de GitHub) a una página con estilo
/// GitHub. Los documentos sin HTML siguen en el visor nativo, que es más rápido.
/// </summary>
static class MarkdownHtml
{
    // Se encapsula Markdig en una clase anidada para que consultar ContainsHtml en documentos sin HTML no cargue Markdig.dll.
    static class Renderer
    {
        // Mismo dialecto que GitHub: tablas, listas de tareas, notas al pie, alertas [!NOTE], ~sub~ ^sup^ ==mark==,
        // autoenlaces y anclas de títulos con el formato de GitHub (#características).
        static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
            .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
            .UseAdvancedExtensions()
            .UseAlertBlocks()
            .Build();

        internal static string ToHtml(string markdown) => Markdig.Markdown.ToHtml(markdown, Pipeline);
    }

    // Solo el script propio de la página puede ejecutarse: los <script> y on...= dentro del .md quedan bloqueados.
    static readonly string Nonce = Guid.NewGuid().ToString("N");

    static readonly Lazy<string> Css = new(() =>
    {
        using var reader = new StreamReader(AssetLoader.Open(new Uri("avares://MdViewer/Assets/preview.css")));
        return reader.ReadToEnd();
    });

    // Tema, ancho y visibilidad de Guardar se cambian sin recargar (InvokeScript); agrega botón de copiar a bloques de código.
    const string Script = """
        window.setTheme = dark => document.documentElement.dataset.theme = dark ? 'dark' : 'light';
        window.setWidth = px => document.documentElement.style.setProperty('--max-width', px + 'px');
        window.setCanSave = canSave => document.getElementById('btn-save')?.classList.toggle('hidden', !canSave);
        window.setCanReveal = v => document.documentElement.dataset.canReveal = v ? 'true' : 'false';
        const icon = '<svg viewBox="0 0 16 16"><path d="M5.5,1.5H13.5A1,1 0 0 1 14.5,2.5V10.5A1,1 0 0 1 13.5,11.5H5.5A1,1 0 0 1 4.5,10.5V2.5A1,1 0 0 1 5.5,1.5Z M4.5,4.5H2.5A1,1 0 0 0 1.5,5.5V13.5A1,1 0 0 0 2.5,14.5H10.5A1,1 0 0 0 11.5,13.5V11.5"/></svg>';
        for (const pre of document.querySelectorAll('pre')) {
          const wrap = document.createElement('div');
          wrap.className = 'code-block';
          const bar = document.createElement('div');
          bar.className = 'code-toolbar';
          const button = document.createElement('button');
          button.className = 'copy'; button.title = 'Copiar'; button.innerHTML = icon;
          button.onclick = () => {
            const text = document.createElement('textarea');
            text.value = (pre.querySelector('code') ?? pre).innerText;
            document.body.append(text); text.select(); document.execCommand('copy'); text.remove();
          };
          bar.append(button);
          pre.parentNode.insertBefore(wrap, pre);
          wrap.append(bar, pre);
        }
        let ctxMenu, ctxCopy, ctxReveal;
        const hideCtx = () => ctxMenu?.classList.add('hidden');
        const ensureCtx = () => {
          if (ctxMenu) return ctxMenu;
          ctxMenu = document.createElement('div');
          ctxMenu.className = 'ctx-menu hidden';
          const add = (label, shortcut, fn) => {
            const b = document.createElement('button');
            b.type = 'button'; b.className = 'ctx-item';
            const s = document.createElement('span'); s.textContent = label; b.append(s);
            if (shortcut) { const k = document.createElement('span'); k.className = 'ctx-shortcut'; k.textContent = shortcut; b.append(k); }
            b.onclick = e => { e.stopPropagation(); hideCtx(); fn(); };
            ctxMenu.append(b);
            return b;
          };
          const sep = () => { const d = document.createElement('div'); d.className = 'ctx-sep'; ctxMenu.append(d); };
          ctxCopy = add('Copiar', 'Ctrl+C', () => document.execCommand('copy'));
          add('Seleccionar todo', 'Ctrl+A', () => {
            const r = document.createRange();
            const kids = [...document.body.children].filter(el => !el.classList.contains('doc-actions') && !el.classList.contains('ctx-menu') && el.tagName !== 'SCRIPT');
            if (!kids.length) return;
            r.setStartBefore(kids[0]); r.setEndAfter(kids[kids.length - 1]);
            const sel = window.getSelection(); sel.removeAllRanges(); sel.addRange(r);
          });
          add('Copiar contenido Markdown', '', () => { location.href = 'mdviewer://copy-md'; });
          sep();
          add('Editar documento', '', () => { location.href = 'mdviewer://edit'; });
          add('Exportar...', '', () => { location.href = 'mdviewer://export'; });
          ctxReveal = add('Mostrar en el explorador de archivos', '', () => { location.href = 'mdviewer://reveal'; });
          document.body.append(ctxMenu);
          return ctxMenu;
        };
        document.addEventListener('contextmenu', e => {
          e.preventDefault();
          const m = ensureCtx();
          ctxCopy.disabled = !(window.getSelection()?.toString().length > 0);
          ctxReveal.disabled = document.documentElement.dataset.canReveal !== 'true';
          m.classList.remove('hidden');
          const r = m.getBoundingClientRect();
          m.style.left = Math.max(4, Math.min(e.clientX, window.innerWidth - r.width - 4)) + 'px';
          m.style.top = Math.max(4, Math.min(e.clientY, window.innerHeight - r.height - 4)) + 'px';
        });
        document.addEventListener('click', hideCtx);
        document.addEventListener('scroll', hideCtx, true);
        document.addEventListener('keydown', e => { if (e.key === 'Escape') hideCtx(); });
        window.addEventListener('resize', hideCtx);
        window.addEventListener('blur', hideCtx);
        """;

    static int _pageSlot;

    /// <summary>
    /// True si el documento tiene etiquetas o comentarios HTML fuera de bloques de código e inline code.
    /// Escáner lineal sin asignaciones ni riesgo de backtracking en cercas de código sin cerrar.
    /// </summary>
    public static bool ContainsHtml(string markdown)
    {
        if (string.IsNullOrEmpty(markdown) || !markdown.Contains('<')) return false;
        return ContainsHtmlOutsideCode(markdown.AsSpan());
    }

    static bool ContainsHtmlOutsideCode(ReadOnlySpan<char> text)
    {
        var i = 0;
        char fenceChar = '\0';
        var fenceLen = 0;

        while (i < text.Length)
        {
            if (fenceLen > 0)
            {
                if (IsClosingFenceLine(text, ref i, fenceChar, fenceLen))
                {
                    fenceLen = 0;
                }
                continue;
            }

            // Al comienzo de línea, detectar apertura de bloque de código cercado (``` o ~~~)
            if ((i == 0 || text[i - 1] == '\n') && TryMatchFenceOpen(text, i, out var fc, out var fl, out var nextLine))
            {
                fenceChar = fc;
                fenceLen = fl;
                i = nextLine;
                continue;
            }

            var ch = text[i];
            if (ch == '`')
            {
                i = SkipInlineCodeSpan(text, i);
                continue;
            }

            if (ch == '<' && IsHtmlTagAt(text[i..]))
            {
                return true;
            }

            i++;
        }

        return false;
    }

    static bool TryMatchFenceOpen(ReadOnlySpan<char> text, int lineStart, out char fenceChar, out int fenceLen, out int nextLine)
    {
        fenceChar = '\0';
        fenceLen = 0;
        nextLine = lineStart;

        var i = lineStart;
        var spaces = 0;
        while (i < text.Length && text[i] == ' ' && spaces < 4)
        {
            spaces++;
            i++;
        }
        if (spaces >= 4 || i >= text.Length) return false;

        var ch = text[i];
        if (ch is not ('`' or '~')) return false;

        var count = 0;
        while (i < text.Length && text[i] == ch)
        {
            count++;
            i++;
        }
        if (count < 3) return false;

        // En CommonMark una info-string de bloque ``` no puede contener otro backtick (si lo tiene, es código inline en línea)
        var lineEnd = text[i..].IndexOf('\n');
        var restOfLine = lineEnd < 0 ? text[i..] : text.Slice(i, lineEnd);
        if (ch == '`' && restOfLine.Contains('`')) return false;

        fenceChar = ch;
        fenceLen = count;
        nextLine = lineEnd < 0 ? text.Length : i + lineEnd + 1;
        return true;
    }

    static bool IsClosingFenceLine(ReadOnlySpan<char> text, ref int i, char fenceChar, int minLen)
    {
        var start = i;
        var spaces = 0;
        while (i < text.Length && text[i] == ' ' && spaces < 4)
        {
            spaces++;
            i++;
        }

        if (spaces < 4 && i < text.Length && text[i] == fenceChar)
        {
            var count = 0;
            while (i < text.Length && text[i] == fenceChar)
            {
                count++;
                i++;
            }
            if (count >= minLen)
            {
                while (i < text.Length && text[i] is ' ' or '\t' or '\r') i++;
                if (i == text.Length || text[i] == '\n')
                {
                    if (i < text.Length) i++;
                    return true;
                }
            }
        }

        var nl = text[start..].IndexOf('\n');
        i = nl < 0 ? text.Length : start + nl + 1;
        return false;
    }

    static int SkipInlineCodeSpan(ReadOnlySpan<char> text, int start)
    {
        var openTicks = 0;
        var i = start;
        while (i < text.Length && text[i] == '`')
        {
            openTicks++;
            i++;
        }

        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                var closeTicks = 0;
                while (i < text.Length && text[i] == '`')
                {
                    closeTicks++;
                    i++;
                }
                if (closeTicks == openTicks) return i;
            }
            else
            {
                i++;
            }
        }

        // Sin cierre equivalente: los backticks son texto literal
        return start + openTicks;
    }

    static bool IsHtmlTagAt(ReadOnlySpan<char> slice)
    {
        if (slice.StartsWith("<!--", StringComparison.Ordinal)) return true;
        if (slice.Length < 3) return false;

        var i = 1;
        if (slice[i] == '/')
        {
            i++;
            if (i >= slice.Length) return false;
        }

        var first = slice[i];
        if (!((first >= 'A' && first <= 'Z') || (first >= 'a' && first <= 'z'))) return false;
        i++;

        while (i < slice.Length)
        {
            var c = slice[i];
            if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-')
            {
                i++;
                continue;
            }
            break;
        }

        if (i >= slice.Length) return false;
        if (slice[i] == '>') return true;
        if (slice[i] == '/' && i + 1 < slice.Length && slice[i + 1] == '>') return true;
        if (!char.IsWhiteSpace(slice[i])) return false;

        i++;
        while (i < slice.Length)
        {
            var c = slice[i];
            if (c == '<') return false;
            if (c == '>') return true;
            i++;
        }
        return false;
    }

    /// <summary>
    /// Escribe la página en un archivo temporal y devuelve su dirección. Se abre como archivo (no como texto) para
    /// que el navegador permita cargar las imágenes locales; &lt;base&gt; las resuelve desde la carpeta del documento.
    /// </summary>
    public static Uri WritePage(string markdown, string? documentFolder, bool dark, double maxWidth, bool canSave = false, bool canReveal = false)
    {
        var slot = (Interlocked.Increment(ref _pageSlot) & 1);
        var page = Path.Combine(Path.GetTempPath(), "MdViewer", $"vista-{slot}.html");
        Directory.CreateDirectory(Path.GetDirectoryName(page)!);
        var baseHref = documentFolder is null
            ? ""
            : $"<base href=\"{new Uri(Path.TrimEndingDirectorySeparator(documentFolder) + Path.DirectorySeparatorChar).AbsoluteUri}\">";
        File.WriteAllText(page, ToHtml(markdown, baseHref, dark, maxWidth, canSave, canReveal));
        return new Uri(page);
    }

    static string ToHtml(string markdown, string baseHref, bool dark, double maxWidth, bool canSave, bool canReveal) =>
        ToHtml(markdown, Css.Value, baseHref, dark, maxWidth, canSave, canReveal);

    internal static string ToHtml(string markdown, string css, string baseHref, bool dark, double maxWidth, bool canSave = false, bool canReveal = false) => $$"""
        <!DOCTYPE html>
        <html data-theme="{{(dark ? "dark" : "light")}}" data-can-reveal="{{(canReveal ? "true" : "false")}}" style="--max-width:{{maxWidth:0}}px">
        <head>
        <meta charset="utf-8">
        {{baseHref}}
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src * data: file:; media-src * file:; style-src 'unsafe-inline'; script-src 'nonce-{{Nonce}}'">
        <style>{{css}}</style>
        </head>
        <body>
        <div class="doc-actions">
        <a href="mdviewer://edit" title="Editar" aria-label="Editar"><svg viewBox="0 0 16 16"><path d="M10.5,2.5 L13.5,5.5 L5.5,13.5 L2.5,13.5 L2.5,10.5 Z M8.5,4.5 L11.5,7.5"/></svg></a>
        <a id="btn-save" href="mdviewer://save" title="Guardar (Ctrl+S)" aria-label="Guardar"{{(canSave ? "" : " class=\"hidden\"")}}><svg viewBox="0 0 16 16"><path d="M2.5,2.5 H11 L13.5,5 V13.5 H2.5 Z M5,2.5 V6 H10 V2.5 M5,13.5 V9.5 H11 V13.5"/></svg></a>
        <a href="mdviewer://close" title="Cerrar documento" aria-label="Cerrar documento"><svg viewBox="0 0 16 16"><path d="M4,4 L12,12 M12,4 L4,12"/></svg></a>
        </div>
        {{Renderer.ToHtml(markdown)}}
        <script nonce="{{Nonce}}">{{Script}}</script>
        </body>
        </html>
        """;
}
