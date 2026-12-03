using System;
using System.IO;

namespace ArtifactVNManager.Core.Library;

public static class LocalGameExecutable
{
    private const string MissingExecutableMessage = "请选择存在的本地游戏启动文件。";

    public static bool IsAppBundle(string path) =>
        OperatingSystem.IsMacOS() && Path.GetExtension(path).Equals(".app", StringComparison.OrdinalIgnoreCase);

    /// <summary>检查已有启动路径是否可用。为游戏指定新启动项时使用 Validate 执行平台校验。</summary>
    public static bool Exists(string? path) => path is not null && Path.IsPathFullyQualified(path)
        && LaunchTargetExists(path);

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

        bool hasValidPaths = Exists(executable) && (string.IsNullOrWhiteSpace(directory)
            || Path.IsPathFullyQualified(directory) && Directory.Exists(directory));
        return hasValidPaths ? "installed" : "missing_path";
    }

    public static void Validate(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException(MissingExecutableMessage);

        if (OperatingSystem.IsWindows() && !Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Windows 游戏的启动文件必须为 .exe。");

        if (!LaunchTargetExists(path))
            throw new ArgumentException(MissingExecutableMessage);
    }

    private static bool LaunchTargetExists(string path) =>
        IsAppBundle(path) ? Directory.Exists(path) : File.Exists(path);
}
