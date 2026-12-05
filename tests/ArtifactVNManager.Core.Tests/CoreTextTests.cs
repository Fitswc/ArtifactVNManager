using ArtifactVNManager.Core.Library;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class CoreTextTests
{
    [Fact]
    public void TagsAreDeduplicatedAndChineseFirst()
    {
        string[] tags = GameTags.Combine(["RPG", "角色扮演"], ["rpg", "ＡＤＶ"]);

        Assert.Equal(["角色扮演", "RPG", "ＡＤＶ"], tags);
    }

    [Fact]
    public void NameKeysNormalizeWidthSpaceAndCase()
    {
        var keys = GameNames.Keys("Ｆａｔｅ  stay night", "fate stay night", null, " ");

        Assert.Single(keys);
    }

    [Theory]
    [InlineData("2020", 2020)]
    [InlineData("2020-04", 2020)]
    [InlineData("2020-04-24", 2020)]
    [InlineData("2020-4-1", null)]
    [InlineData("abcd", null)]
    [InlineData("", null)]
    public void ReleaseYearParsesKnownFormats(string value, int? expected) =>
        Assert.Equal(expected, GameReleaseDate.GetYear(value));

    [Fact]
    public void ScraperIdsRoundTripThroughMixedPrefix()
    {
        var ids = ScraperGameIds.From("mixed", "vndb:v123", new ScrapedGameDetails(BangumiId: "456", YmgalId: "789"));
        var applied = ids.ApplyTo(null);

        Assert.Equal("v123", ids.VndbId);
        Assert.Equal("456", ids.BangumiId);
        Assert.Equal("789", ids.YmgalId);
        Assert.Equal("v123", applied.VndbId);
        Assert.Equal("456", applied.BangumiId);
        Assert.Equal("789", applied.YmgalId);
        Assert.Null(applied.SteamAppId);
    }
}
