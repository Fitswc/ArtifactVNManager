using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace GalManager.Infrastructure.Data;

public sealed record MarkdownNote(string Text, bool Exists);

public sealed class MarkdownNoteChangedException()
    : InvalidOperationException("笔记已被其他编辑器修改。当前草稿已保留，请复制草稿后重新载入。");

public sealed class MarkdownNoteService(AppDataPaths paths, GameRepository games)
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly object _writeLock = new();

    public MarkdownNote Read(string gameId) => ReadFile(ResolvePath(gameId));

    public MarkdownNote Save(string gameId, MarkdownNote original, string text)
    {
        lock (_writeLock)
        {
            string path = ResolvePath(gameId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bool created = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    using (var writer = new StreamWriter(stream, Utf8, leaveOpen: true))
                        writer.Write(text);
                    stream.Flush(flushToDisk: true);
                }
                if (ReadFile(path) != original)
                    throw new MarkdownNoteChangedException();
                File.Move(temporary, path, overwrite: original.Exists);
                created = false;
                return new(text, true);
            }
            finally
            {
                if (created)
                    File.Delete(temporary);
            }
        }
    }

    public void OpenInEditor(string gameId)
    {
        string path = ResolvePath(gameId);
        var current = ReadFile(path);
        if (!current.Exists)
            Save(gameId, current, "");
        using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private string ResolvePath(string gameId)
    {
        string folder = Path.Combine(paths.RootDirectory, "notes");
        string filename = Path.GetFullPath(games.ReadNotePath(gameId), paths.RootDirectory);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetDirectoryName(filename), folder, comparison)
            || !Path.GetExtension(filename).Equals(".md", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("笔记路径无效。");
        return filename;
    }

    private static MarkdownNote ReadFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: true);
            return new(reader.ReadToEnd(), true);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return new("", false);
        }
    }
}
