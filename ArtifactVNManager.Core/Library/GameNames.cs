using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ArtifactVNManager.Core.Library;

public static class GameNames
{
    /// <summary>生成用于去重和匹配的标题键。统一兼容字符与空白，并忽略大小写。参见 docs/scrapers.md。</summary>
    public static HashSet<string> Keys(params string?[] titles) =>
        titles.Select(NormalizeTitle).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static HashSet<string> Keys(ScrapedGame game) => Keys(
        [game.Title, game.OriginalTitle, game.ChineseTitle, .. game.Details?.Aliases ?? []]);

    private static string? NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return null;

        string[] words = title.Normalize(NormalizationForm.FormKC)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', words);
    }
}
