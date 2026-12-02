using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ArtifactVNManager.Core.Library;

public static class GameTags
{
    public static string[] Combine(params IEnumerable<string?>?[] sources) =>
    [
        .. sources.OfType<IEnumerable<string?>>().SelectMany(tags => tags)
            .Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag!.Trim())
            .DistinctBy(tag => tag.Normalize(NormalizationForm.FormKC), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(IsChinese)
    ];

    private static bool IsChinese(string tag) =>
        tag.Any(character => character is >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF')
        && !tag.Any(character => character is >= '\u3040' and <= '\u30FF' or >= '\uFF66' and <= '\uFF9F');
}
