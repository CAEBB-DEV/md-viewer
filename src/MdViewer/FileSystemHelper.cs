using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace MdViewer;

internal static class FileSystemHelper
{
    public static bool RevealInFileManager(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        string fullPath;
        try { fullPath = Path.GetFullPath(path); }
        catch (Exception) { return false; }

        var isFile = File.Exists(fullPath);
        var targetDir = isFile
            ? Path.GetDirectoryName(fullPath)
            : Directory.Exists(fullPath)
                ? fullPath
                : Path.GetDirectoryName(fullPath);

        if (string.IsNullOrEmpty(targetDir) || (!isFile && !Directory.Exists(targetDir)))
            return false;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                var args = isFile ? $"/select,\"{fullPath}\"" : $"\"{targetDir}\"";
                using var _ = Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = false });
                return true;
            }

            if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                if (isFile) psi.ArgumentList.Add("-R");
                psi.ArgumentList.Add(isFile ? fullPath : targetDir);
                using var _ = Process.Start(psi);
                return true;
            }

            if (OperatingSystem.IsLinux())
            {
                if (isFile)
                {
                    var uri = new Uri(fullPath).AbsoluteUri;
                    _ = Task.Run(() =>
                    {
                        if (!TryDbusShowItem(uri))
                            StartXdgOpen(targetDir);
                    });
                    return true;
                }

                return StartXdgOpen(targetDir);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or IOException)
        {
            return false;
        }

        return false;
    }

    static bool TryDbusShowItem(string fileUri)
    {
        try
        {
            var psi = new ProcessStartInfo("dbus-send")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.ArgumentList.Add("--session");
            psi.ArgumentList.Add("--print-reply");
            psi.ArgumentList.Add("--dest=org.freedesktop.FileManager1");
            psi.ArgumentList.Add("/org/freedesktop/FileManager1");
            psi.ArgumentList.Add("org.freedesktop.FileManager1.ShowItems");
            psi.ArgumentList.Add($"array:string:{fileUri}");
            psi.ArgumentList.Add("string:");

            using var proc = Process.Start(psi);
            if (proc is null) return false;
            return proc.WaitForExit(1500) && proc.ExitCode == 0;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or IOException)
        {
            return false;
        }
    }

    static bool StartXdgOpen(string path)
    {
        try
        {
            var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
            psi.ArgumentList.Add(path);
            using var _ = Process.Start(psi);
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or IOException)
        {
            return false;
        }
    }
}
