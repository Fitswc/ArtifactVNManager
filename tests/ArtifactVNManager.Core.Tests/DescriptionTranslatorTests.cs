using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class DescriptionTranslatorTests
{
    [Theory]
    [InlineData("这是一段中文简介，不需要翻译。", false)]
    [InlineData("This is an English description.", true)]
    [InlineData("これは日本語の紹介です。", true)]
    [InlineData("[SPOILER]这是一段中文简介，包含标记。[/SPOILER]", false)]
    [InlineData("中文 English mixed 内容 更多中文", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void NeedsTranslationDetectsNonChineseText(string? text, bool expected) =>
        Assert.Equal(expected, DescriptionTranslator.NeedsTranslation(text));
}
