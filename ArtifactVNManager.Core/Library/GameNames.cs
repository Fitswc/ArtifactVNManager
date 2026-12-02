using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ArtifactVNManager.Core.Library;

public static class GameNames
{
    public static HashSet<string> Keys(params string?[] titles) =>
        new(titles.Where(title => !string.IsNullOrWhiteSpace(title)).Select(title =>
            string.Join(" ", title!.Normalize(NormalizationForm.FormKC).Split((char[]?)null,
                StringSplitOptions.RemoveEmptyEntries))), StringComparer.OrdinalIgnoreCase);

    public static HashSet<string> Keys(ScrapedGame game) => Keys(
        [game.Title, game.OriginalTitle, game.ChineseTitle, .. game.Details?.Aliases ?? []]);
}
