using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ArtifactVNManager.Core.Library;

public static class GameTags
{
    /// <summary>按归一化结果去重，保留首次出现的显示写法。含汉字且无假名的标签优先，每组内保留原先顺序。</summary>
    public static string[] Combine(params IEnumerable<string?>?[] sources) =>
    [
        .. sources.SelectMany(tags => tags ?? [])
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag!.Trim())
            .DistinctBy(tag => tag.Normalize(NormalizationForm.FormKC), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(HasHanWithoutKana)
    ];

    private static bool HasHanWithoutKana(string tag) =>
        tag.Any(character => character is >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF')
        && !tag.Any(character => character is >= '\u3040' and <= '\u30FF' or >= '\uFF66' and <= '\uFF9F');
}
