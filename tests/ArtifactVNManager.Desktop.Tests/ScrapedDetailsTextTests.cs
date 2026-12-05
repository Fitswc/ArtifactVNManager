using ArtifactVNManager.ViewModels;
using Xunit;

namespace ArtifactVNManager.Desktop.Tests;

public sealed class ScrapedDetailsTextTests
{
    [Theory]
    [InlineData("正文", "正文")]
    [InlineData("[SPOILER]剧透[/SPOILER]正文", "[SPOILER]剧透[/SPOILER]正文")]
    [InlineData(null, "暂无简介。")]
    [InlineData("", "暂无简介。")]
    public void FormatKeepsTextAndFallsBackWhenEmpty(string? description, string expected)
    {
        Assert.Equal(expected, ScrapedDetailsText.Format(description, null));
    }
}
