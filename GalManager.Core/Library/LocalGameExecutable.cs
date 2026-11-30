using System;
using System.IO;

namespace GalManager.Core.Library;

public static class LocalGameExecutable
{
    public static void Validate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("请选择存在的本地游戏启动文件。");

        string extension = Path.GetExtension(path);
        if (OperatingSystem.IsWindows() && !extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Windows 游戏的启动文件必须为 .exe。");

        bool isAppBundle = OperatingSystem.IsMacOS() && extension.Equals(".app", StringComparison.OrdinalIgnoreCase);
        if (!File.Exists(path) && !(isAppBundle && Directory.Exists(path)))
            throw new ArgumentException("请选择存在的本地游戏启动文件。");
    }
}
