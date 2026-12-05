using System;
using System.IO;
using ArtifactVNManager.Core.Library;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class LocalGameScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avn-scan-" + Guid.NewGuid().ToString("N"));

    public LocalGameScannerTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ScanFindsGameExecutableAndSkipsUninstaller()
    {
        string folder = Path.Combine(_root, "我的游戏");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "game.exe"), [0]);
        File.WriteAllBytes(Path.Combine(folder, "unins000.exe"), [0]);

        var scan = LocalGameScanner.Scan(_root, [], TestContext.Current.CancellationToken);

        var candidate = Assert.Single(scan.Candidates);
        Assert.Equal(folder, candidate.InstallDirectory);
        Assert.EndsWith("game.exe", candidate.ExecutablePath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ScanMarksKnownExecutablesAsAlreadyInLibrary()
    {
        string folder = Path.Combine(_root, "已知");
        Directory.CreateDirectory(folder);
        string executable = Path.Combine(folder, "known.exe");
        File.WriteAllBytes(executable, [0]);

        var scan = LocalGameScanner.Scan(_root, [executable], TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(scan.Candidates).IsAlreadyInLibrary);
    }
}
