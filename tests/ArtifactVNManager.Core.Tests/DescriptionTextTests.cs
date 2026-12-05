using ArtifactVNManager.Core.Library;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class DescriptionTextTests
{
    [Theory]
    [InlineData("[SPOILER]剧透内容[/SPOILER]", "剧透内容")]
    [InlineData("[SPOILER]剧透[/SPOILER]正文", "剧透正文")]
    [InlineData("[TakeFromVndb: v123]简介", "简介")]
    [InlineData("前段[EditedFrom example]后段", "前段后段")]
    [InlineData("[Taken from [URL=https://example.com/1/]Steam[/URL]]", "")]
    [InlineData("普通方括号 [注] 保留", "普通方括号 [注] 保留")]
    [InlineData(null, null)]
    public void CleanStripsTagsAndKeepsSpoilerText(string? input, string? expected) =>
        Assert.Equal(expected, DescriptionText.Clean(input));

    [Fact]
    public void CleanCollapsesBlankLines()
    {
        string cleaned = DescriptionText.Clean("第一段\n\n\n\n第二段")!;

        Assert.Equal("第一段\n\n第二段", cleaned);
    }
}
