using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ArtifactVNManager.Core.Library;

public sealed record GameScanCandidate(string Title, string InstallDirectory, string ExecutablePath,
    string? Engine, bool IsLikelyJapanese, bool IsAlreadyInLibrary, bool IsSuggested);

public sealed record LocalGameScan(IReadOnlyList<GameScanCandidate> Candidates, int UnreadableDirectories);

public static class LocalGameScanner
{
    public static StringComparer PathComparer { get; } = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly HashSet<string> SupportDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "_CommonRedist", "redist", "redistributables", "directx", "node_modules", "renpy", "mono",
        "MonoBleedingEdge", "CrashReportClient", "plugins"
    };

    public static LocalGameScan Scan(string root, IEnumerable<string> knownExecutables, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root))
            throw new DirectoryNotFoundException("请选择现有的本地目录。");

        var known = new HashSet<string>(knownExecutables.Select(LocalGameExecutable.NormalizeAbsolutePath)
            .OfType<string>(), PathComparer);
        var directories = new Stack<DirectoryInfo>();
        var candidates = new List<GameScanCandidate>();
        directories.Push(new DirectoryInfo(root));
        int unreadable = 0;

        while (directories.TryPop(out var directory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (LocalGameExecutable.IsAppBundle(directory.FullName))
            {
                if (Directory.Exists(Path.Combine(directory.FullName, "Contents", "MacOS")))
                    candidates.Add(CreateCandidate(directory.Name, directory.Parent!.FullName, directory.FullName, null));
                continue;
            }

            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var subdirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var executables = new List<FileInfo>();
            try
            {
                foreach (var entry in directory.EnumerateFileSystemInfos())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    if (entry is DirectoryInfo subdirectory)
                    {
                        subdirectories.Add(subdirectory.Name);
                        if (!SupportDirectories.Contains(subdirectory.Name) && !IsPatchTool(subdirectory.Name)
                            && !subdirectory.Name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
                            directories.Push(subdirectory);
                    }
                    else if (entry is FileInfo file)
                    {
                        files.Add(file.Name);
                        if (IsExecutable(file))
                            executables.Add(file);
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                unreadable++;
                continue;
            }

            string? folderEngine = DetectFolderEngine(files, subdirectories);
            var engines = executables.Select(file => subdirectories.Contains(Path.GetFileNameWithoutExtension(file.Name) + "_Data")
                ? "Unity" : folderEngine).ToArray();
            int recognized = engines.Count(engine => engine is not null);
            for (int i = 0; i < executables.Count; i++)
            {
                var file = executables[i];
                var candidate = CreateCandidate(file.Name, directory.FullName, file.FullName, engines[i]);
                candidates.Add(candidate with { IsSuggested = recognized == 1 && engines[i] is not null && !candidate.IsAlreadyInLibrary });
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new(candidates.OrderBy(candidate => candidate.ExecutablePath, PathComparer).ToArray(), unreadable);

        GameScanCandidate CreateCandidate(string name, string directory, string executable, string? engine)
        {
            string title = Path.GetFileNameWithoutExtension(name);
            if (title.ToLowerInvariant() is "game" or "krkr" or "kirikiri" or "bgi" or "artemis" or "launcher")
                title = Path.GetFileName(directory);
            if (string.IsNullOrWhiteSpace(title))
                title = Path.GetFileNameWithoutExtension(name);

            bool japanese = ContainsKana(title) || ContainsKana(Path.GetFileName(directory));
            return new(title, directory, executable, engine, japanese, known.Contains(executable), false);
        }
    }

    private static bool IsExecutable(FileInfo file)
    {
        var extension = file.Extension.ToLowerInvariant();
        if (extension != ".exe" && (OperatingSystem.IsWindows() || extension != ".sh"))
            return false;

        var name = Path.GetFileNameWithoutExtension(file.Name).ToLowerInvariant();
        return !IsPatchTool(name)
            && !name.StartsWith("unins", StringComparison.Ordinal)
            && !name.StartsWith("vcredist", StringComparison.Ordinal)
            && !name.StartsWith("vc_redist", StringComparison.Ordinal)
            && !name.StartsWith("dxsetup", StringComparison.Ordinal)
            && name is not ("setup" or "install" or "installer" or "config" or "configure" or "settings"
                or "configuration" or "crashreporter" or "unitycrashhandler32" or "unitycrashhandler64" or "renpy");
    }

    private static bool IsPatchTool(string name)
    {
        name = name.ToLowerInvariant();
        if (name.Contains("补丁", StringComparison.Ordinal) || name.Contains("補丁", StringComparison.Ordinal)
            || name.Contains("更新パッチ", StringComparison.Ordinal) || name.Contains("修正パッチ", StringComparison.Ordinal))
            return true;

        if ((name.Contains("汉化", StringComparison.Ordinal) || name.Contains("漢化", StringComparison.Ordinal))
            && (name.Contains("升级", StringComparison.Ordinal) || name.Contains("升級", StringComparison.Ordinal)
                || name.Contains("更新", StringComparison.Ordinal) || name.Contains("修正", StringComparison.Ordinal)
                || name.Contains("安装", StringComparison.Ordinal) || name.Contains("安裝", StringComparison.Ordinal)))
            return true;

        return name is "patch" or "patches" or "patcher" or "update" or "updater" or "upgrade" or "hotfix" or "アップデート"
            || name.StartsWith("patch_", StringComparison.Ordinal) || name.StartsWith("patch-", StringComparison.Ordinal)
            || name.StartsWith("update_", StringComparison.Ordinal) || name.StartsWith("update-", StringComparison.Ordinal);
    }

    private static string? DetectFolderEngine(HashSet<string> files, HashSet<string> subdirectories)
    {
        if (subdirectories.Contains("game") && (subdirectories.Contains("renpy")
            || (subdirectories.Contains("lib") && files.Any(path => path.EndsWith(".py", StringComparison.OrdinalIgnoreCase)))))
            return "Ren'Py";
        if (files.Any(path => path.EndsWith(".xp3", StringComparison.OrdinalIgnoreCase)))
            return "Kirikiri";
        if (files.Contains("BGI.gdb") || files.Contains("Buriko.exe") || files.Contains("BGI.exe"))
            return "BGI";
        if (files.Contains("artemis.exe") || files.Contains("artemis.dll") || files.Contains("system.iet"))
            return "Artemis";
        return null;
    }

    private static bool ContainsKana(string value) => value.Any(character =>
        character is >= '\u3041' and <= '\u3096' or >= '\u30a1' and <= '\u30fa' or >= '\uff66' and <= '\uff9d');
}
