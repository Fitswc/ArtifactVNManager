using System;
using System.IO;
using System.Linq;
using System.Threading;
using ArtifactVNManager.Core.Library;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class LocalGameScannerTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("ArtifactVNManager-Scan-");

    [Fact]
    public void DetectsEngineSignaturesAndRetainsUncertainAndDuplicateCandidatesForReview()
    {
        string kirikiri = CreateFile("作品かな", "game.exe");
        CreateFile("作品かな", "data.xp3");
        CreateFile("作品かな", "config.exe");
        CreateFile("作品かな", "unins001.exe");
        CreateFile("作品かな", "vcredist_x64.exe");
        CreateFile("作品かな", "dxsetup.exe");
        string unity = CreateFile("nested/UnityNovel", "Novel.exe");
        _directory.CreateSubdirectory("nested/UnityNovel/Novel_Data");
        CreateFile("nested/UnityNovel", "UnityCrashHandler64.exe");
        CreateFile("nested/UnityNovel/Novel_Data", "helper.exe");
        string renpy = CreateFile("nested/RenpyNovel", "Novel.exe");
        _directory.CreateSubdirectory("nested/RenpyNovel/game");
        _directory.CreateSubdirectory("nested/RenpyNovel/renpy");
        string bgi = CreateFile("BGI", "BGI.exe");
        CreateFile("BGI", "BGI.gdb");
        string artemis = CreateFile("Artemis", "artemis.exe");
        CreateFile("Artemis", "artemis.dll");
        string uncertain = CreateFile("Unknown", "Unknown.exe");

        var scan = LocalGameScanner.Scan(_directory.FullName, [kirikiri], CancellationToken.None);

        Assert.Equal(0, scan.UnreadableDirectories);
        Assert.Equal(6, scan.Candidates.Count);
        var found = scan.Candidates.ToDictionary(candidate => candidate.ExecutablePath);
        Assert.Equal("Kirikiri", found[kirikiri].Engine);
        Assert.Equal("作品かな", found[kirikiri].Title);
        Assert.True(found[kirikiri].IsLikelyJapanese);
        Assert.True(found[kirikiri].IsAlreadyInLibrary);
        Assert.False(found[kirikiri].IsSuggested);
        Assert.Equal("Unity", found[unity].Engine);
        Assert.True(found[unity].IsSuggested);
        Assert.Equal("Ren'Py", found[renpy].Engine);
        Assert.Equal("BGI", found[bgi].Engine);
        Assert.Equal("Artemis", found[artemis].Engine);
        Assert.Null(found[uncertain].Engine);
        Assert.False(found[uncertain].IsSuggested);
    }

    [Fact]
    public void CancellationStopsBeforeReturningCandidates()
    {
        CreateFile("Found", "Game.exe");
        Assert.Throws<OperationCanceledException>(() => LocalGameScanner.Scan(_directory.FullName, [], new(true)));
    }

    [Fact]
    public void AmbiguousLaunchersAreOfferedWithoutPreselectingEither()
    {
        var launcher = CreateFile("Novel", "Game.exe");
        var alternate = CreateFile("Novel", "Alternate.exe");
        CreateFile("Novel", "data.xp3");
        var normalizedDuplicate = Path.Combine(Path.GetDirectoryName(launcher)!, "assets", "..", "Game.exe");

        var scan = LocalGameScanner.Scan(_directory.FullName, [normalizedDuplicate], CancellationToken.None);

        Assert.Equal(2, scan.Candidates.Count);
        Assert.All(scan.Candidates, candidate =>
        {
            Assert.Equal("Kirikiri", candidate.Engine);
            Assert.False(candidate.IsSuggested);
        });
        Assert.True(Assert.Single(scan.Candidates, candidate => candidate.ExecutablePath == launcher).IsAlreadyInLibrary);
        Assert.False(Assert.Single(scan.Candidates, candidate => candidate.ExecutablePath == alternate).IsAlreadyInLibrary);
    }

    [Fact]
    public void MissingScanRootFailsInsteadOfReturningAnEmptyLibrary()
    {
        var missing = Path.Combine(_directory.FullName, "moved");

        Assert.Throws<DirectoryNotFoundException>(() => LocalGameScanner.Scan(missing, [], CancellationToken.None));
    }

    [Fact]
    public void SkipsPatchToolsAndBackupCopiesAndKeepsTranslatedLaunchers()
    {
        var game = CreateFile("Novel", "视觉小说-汉化.exe");
        var translated = CreateFile("另一个游戏-漢化", "Game.exe");
        CreateFile("Novel", "data.xp3");
        CreateFile("Novel", "汉化升级.exe");
        CreateFile("Novel", "漢化安裝.exe");
        CreateFile("Novel", "1.1 更新补丁.exe");
        CreateFile("Novel", "updater.exe");
        CreateFile("Novel", "patch-1.2.exe");
        CreateFile("Novel/汉化补丁备份/汉化修正补丁", "视觉小说-汉化.exe");
        CreateFile("Novel/patches", "copy.exe");

        var scan = LocalGameScanner.Scan(_directory.FullName, [], CancellationToken.None);

        Assert.Equal(2, scan.Candidates.Count);
        var candidate = Assert.Single(scan.Candidates, entry => entry.ExecutablePath == game);
        Assert.True(candidate.IsSuggested);
        Assert.Single(scan.Candidates, entry => entry.ExecutablePath == translated);
    }

    private string CreateFile(string directory, string filename)
    {
        string path = Path.Combine(_directory.CreateSubdirectory(directory).FullName, filename);
        File.WriteAllText(path, "");
        return path;
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
