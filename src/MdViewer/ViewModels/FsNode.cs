using System;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;

namespace MdViewer.ViewModels;

/// <summary>Carpeta o archivo .md del explorador. Las carpetas cargan su contenido al expandirse.</summary>
public partial class FsNode : ObservableObject
{
    static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    bool _loaded;

    public string Name { get; private set; }
    /// <summary>Nombre visible en el explorador (sin la extensión .md en archivos).</summary>
    public string DisplayName => IsFolder ? Name : StripMdExtension(Name);

    internal static string StripMdExtension(string name) =>
        name.Length > 3 && name.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            ? name[..^3]
            : name;
    /// <summary>Ruta en disco; vacía en un documento nuevo que aún no se guardó ("Sin título").</summary>
    public string FullPath { get; private set; }
    public bool IsFolder { get; }
    public ObservableCollection<FsNode> Children { get; } = [];

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    public FsNode(string name, string fullPath, bool isFolder)
    {
        Name = name;
        FullPath = fullPath;
        IsFolder = isFolder;
        if (isFolder) Children.Add(new FsNode("", "", false)); // marcador para que aparezca la flecha
    }

    // Filtro multiplataforma: carpetas que no contienen archivos markdown de usuario y saturan el árbol
    internal static readonly HashSet<string> ExcludedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".svn", ".hg", "node_modules", ".vs", ".idea", ".vscode", "bin", "obj",
        ".cache", ".local", "dist", "build", "$RECYCLE.BIN", "System Volume Information",
        ".Trash", ".Trashes"
    };

    partial void OnIsExpandedChanged(bool value)
    {
        if (!value || !IsFolder || _loaded) return;
        _loaded = true;
        _ = LoadChildrenAsync();
    }

    async Task LoadChildrenAsync()
    {
        var path = FullPath;

        // I/O en segundo plano para no congelar el hilo principal de la interfaz
        var (dirs, files) = await Task.Run(() =>
        {
            var dirResults = new List<string>();
            var fileResults = new List<string>();

            try
            {
                foreach (var dir in Directory.EnumerateDirectories(path, "*", Options))
                {
                    var name = Path.GetFileName(dir);
                    if (!ExcludedDirs.Contains(name))
                        dirResults.Add(dir);
                }
                dirResults.Sort(StringComparer.CurrentCultureIgnoreCase);

                foreach (var file in Directory.EnumerateFiles(path, "*.md", Options))
                {
                    fileResults.Add(file);
                }
                fileResults.Sort(StringComparer.CurrentCultureIgnoreCase);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // Carpeta sin permisos, inaccesible o desconectada: se omite limpiamente
            }

            return (dirResults, fileResults);
        });

        // La actualización de Children (ObservableCollection) ocurre al regresar al UI Thread
        Children.Clear();
        foreach (var dir in dirs)
            Children.Add(new FsNode(Path.GetFileName(dir), dir, true));
        foreach (var file in files)
            Children.Add(new FsNode(Path.GetFileName(file), file, false));
    }

    /// <summary>Agregado por el usuario (primer nivel del explorador): muestra el botón ✕ para cerrarlo.</summary>
    public bool IsRoot { get; init; }

    // ---------- Solo archivos abiertos (panel "Archivos" o vista previa): cada uno guarda su propio estado ----------

    /// <summary>Texto actual en memoria; null hasta que se abre por primera vez.</summary>
    public string? Content { get; set; }

    /// <summary>Instancia de TextDocument (de AvaloniaEdit) creada bajo demanda al editar, conservando su historial.</summary>
    public object? EditorDocument { get; set; }

    internal DateTime? LastWriteUtc { get; set; }
    internal long FileLength { get; set; } = -1;
    internal string? HtmlCheckedContent { get; set; }
    internal bool CachedUsesHtml { get; set; }

    /// <summary>Tiene cambios sin guardar: el panel "Archivos" lo marca con ●.</summary>
    [ObservableProperty]
    public partial bool IsDirty { get; set; }

    /// <summary>Estaba en modo edición la última vez que se mostró.</summary>
    public bool IsEditing { get; set; }

    /// <summary>Documento nuevo que todavía no tiene archivo en disco (se pide la ubicación al guardarlo).</summary>
    public bool IsUntitled => FullPath.Length == 0;

    /// <summary>Documento nuevo sin archivo: se muestra con este nombre hasta que se guarda.</summary>
    public static FsNode Untitled(string name, string content = "") =>
        new(name, "", false) { IsRoot = true, Content = content };

    /// <summary>Al guardar un documento nuevo: pasa a ser ese archivo.</summary>
    public void AssignPath(string path)
    {
        FullPath = path;
        Name = Path.GetFileName(path);
        OnPropertyChanged(nameof(FullPath));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(IsUntitled));
    }

    /// <summary>Nodo raíz para una ruta agregada por el usuario (carpeta o archivo).</summary>
    public static FsNode FromPath(string path) => FromKnownType(path, Directory.Exists(path));

    /// <summary>Nodo raíz cuando ya se conoce en segundo plano si la ruta es carpeta.</summary>
    public static FsNode FromKnownType(string path, bool isFolder)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return new FsNode(name.Length > 0 ? name : path, path, isFolder) { IsRoot = true };
    }
}
