using System;
using System.IO;

namespace ArtifactVNManager.Core.Library;

public static class LocalGameExecutable
{
    public static bool IsAppBundle(string path) =>
        OperatingSystem.IsMacOS() && Path.GetExtension(path).Equals(".app", StringComparison.OrdinalIgnoreCase);

    public static bool Exists(string? path) => path is not null && Path.IsPathFullyQualified(path)
        && (IsAppBundle(path) ? Directory.Exists(path) : File.Exists(path));

    public static string? NormalizeAbsolutePath(string? path)
    {
        if (path is null || !Path.IsPathFullyQualified(path))
            return null;
        try
        {
            return Path.GetFullPath(path);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public static string CurrentStatus(string? directory, string? executable)
    {
        if (string.IsNullOrWhiteSpace(directory) && string.IsNullOrWhiteSpace(executable))
            return "not_installed";

        return Exists(executable) && (string.IsNullOrWhiteSpace(directory)
            || (Path.IsPathFullyQualified(directory) && Directory.Exists(directory))) ? "installed" : "missing_path";
    }

    public static void Validate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("请选择存在的本地游戏启动文件。");

        string extension = Path.GetExtension(path);
        if (OperatingSystem.IsWindows() && !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Windows 游戏的启动文件必须为 .exe。");

        if (!Exists(path))
            throw new ArgumentException("请选择存在的本地游戏启动文件。");
    }
}
