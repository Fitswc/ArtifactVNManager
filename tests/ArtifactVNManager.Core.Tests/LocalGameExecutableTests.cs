using System;
using System.IO;
using ArtifactVNManager.Core.Library;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class LocalGameExecutableTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ArtifactVNManager-Executable-");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("game.exe")]
    public void RejectsPathsThatDependOnTheWorkingDirectory(string? path)
    {
        Assert.Null(LocalGameExecutable.NormalizeAbsolutePath(path));
        Assert.False(LocalGameExecutable.Exists(path));
        Assert.Throws<ArgumentException>(() => LocalGameExecutable.Validate(path));
    }

    [Fact]
    public void NormalizesAbsoluteSegmentsAndRejectsMalformedPaths()
    {
        var file = Path.Combine(_folder.FullName, "Game.exe");
        Assert.Equal(file, LocalGameExecutable.NormalizeAbsolutePath(Path.Combine(_folder.FullName, "child", "..", "Game.exe")));
        Assert.Null(LocalGameExecutable.NormalizeAbsolutePath(Path.Combine(_folder.FullName, "invalid\0.exe")));
    }

    [Fact]
    public void AGameWithoutLocalPathsIsDistinctFromABrokenLocalLink()
    {
        var executable = Path.Combine(_folder.FullName, "Game.EXE");
        File.WriteAllText(executable, "");

        LocalGameExecutable.Validate(executable);
        Assert.Equal("not_installed", LocalGameExecutable.CurrentStatus(" ", null));
        Assert.Equal("installed", LocalGameExecutable.CurrentStatus(_folder.FullName, executable));
        Assert.Equal("installed", LocalGameExecutable.CurrentStatus(null, executable));
        Assert.Equal("missing_path", LocalGameExecutable.CurrentStatus("relative", executable));
        Assert.Equal("missing_path", LocalGameExecutable.CurrentStatus(Path.Combine(_folder.FullName, "moved"), executable));
        Assert.Equal("missing_path", LocalGameExecutable.CurrentStatus(_folder.FullName, null));
    }

    [Fact]
    public void AppliesThePlatformRulesForLaunchFiles()
    {
        var script = Path.Combine(_folder.FullName, "Game.sh");
        File.WriteAllText(script, "");
        var bundle = _folder.CreateSubdirectory("Game.app").FullName;

        if (OperatingSystem.IsWindows())
            Assert.Throws<ArgumentException>(() => LocalGameExecutable.Validate(script));
        else
            LocalGameExecutable.Validate(script);

        Assert.Equal(OperatingSystem.IsMacOS(), LocalGameExecutable.Exists(bundle));
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
