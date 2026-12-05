using ArtifactVNManager.Core.Library;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class DescriptionTextTests
{
    [Theory]
    [InlineData("[SPOILER]剧透内容[/SPOILER]", "剧透内容")]
    [InlineData("[SPOILER]剧透内容[/SPOILER]正文开始", "剧透内容正文开始")]
    [InlineData("正文[spoiler]剧透[/spoiler]结尾", "正文剧透结尾")]
    [InlineData("[TakeFromVndb: v123]简介正文", "简介正文")]
    [InlineData("前段[EditedFrom example]后段", "前段后段")]
    [InlineData("[Taken from [URL=https://example.com/app/1/]Steam[/URL]]", "")]
    [InlineData("[Edited from [URL=https://example.com/app/1/]Steam[/URL]]正文", "正文")]
    [InlineData("普通方括号 [注] 保留", "普通方括号 [注] 保留")]
    [InlineData(null, null)]
    public void CleanStripsAnnotationTagsAndKeepsSpoilerText(string? input, string? expected) =>
        Assert.Equal(expected, DescriptionText.Clean(input));

    [Fact]
    public void CleanKeepsSpoilerProseAndDropsSourceMarkup()
    {
        const string input = """
            [SPOILER]When an incident involving a power that transcends human comprehension, Kakeru Niimi, our protagonist, investigates several branches (parallel worlds) in order to settle the matter.[/SPOILER]

            [SPOILER]With the mastermind finally revealed, Sophitia, otherworldly entity set to reclaim the Artifacts, tells him to defeat this person pulling the strings.[/SPOILER]

            [SPOILER]Knowing this, Kakeru divulges about the events in other branches to her.[/SPOILER] All the while uncovering the secrets behind why the Artifacts come to this world, [SPOILER]settling the scores with the Evil Eye's User[/SPOILER]

            [Taken from [URL=https://store.steampowered.com/app/1424660/]Steam[/URL]]
            """;

        string? cleaned = DescriptionText.Clean(input);

        Assert.NotNull(cleaned);
        Assert.Contains("When an incident involving", cleaned);
        Assert.Contains("With the mastermind finally revealed", cleaned);
        Assert.Contains("All the while uncovering the secrets", cleaned);
        Assert.Contains("settling the scores with the Evil Eye's User", cleaned);
        Assert.DoesNotContain("SPOILER", cleaned);
        Assert.DoesNotContain("Taken from", cleaned);
        Assert.DoesNotContain("Steam", cleaned);
        Assert.DoesNotContain("[URL", cleaned);
    }
}
