using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ArtifactVNManager.Core.Library;

namespace ArtifactVNManager.ViewModels;

internal static class ScrapedDetailsText
{
    internal static string Format(string? description, ScrapedGameDetails? details, bool forPreview = true)
    {
        var sections = new List<string> { string.IsNullOrWhiteSpace(description) ? "暂无简介。" : description };
        if (details is null)
            return sections[0];
        if (forPreview && FormatEstimatedPlaytime(details) is { } duration)
            sections.Add($"预计时长　{duration}");
        if (forPreview && details.Characters is { Length: > 0 } characters)
            sections.Add("角色\n" + string.Join("\n", characters.Select(character => character.VoiceActor is { } voice
                ? $"{character.Name}（{voice}）" : character.Name)));
        if (details.VoiceStaff is { Length: > 0 } staff)
        {
            var unlisted = forPreview ? staff
                : staff.Except((details.Characters ?? []).Select(character => character.VoiceActor).OfType<string>()).ToArray();
            if (unlisted.Length > 0)
                sections.Add("声优　" + string.Join("、", unlisted));
        }
        if (forPreview && FormatRatingSources(details) is { } ratings)
            sections.Add("来源评分　" + ratings);
        return string.Join("\n\n", sections);
    }

    internal static string? FormatEstimatedPlaytime(ScrapedGameDetails? details) =>
        details?.LengthMinutes is > 0 and var minutes ? $"{minutes / 60.0:0.#} 小时" : null;

    internal static string? FormatRatingSources(ScrapedGameDetails? details)
    {
        if (details is null)
            return null;

        var ratings = new[] { ("VNDB", details.VndbRating), ("Bangumi", details.BangumiRating), ("月幕 Gal", details.YmgalRating) }
            .Where(rating => rating.Item2 is not null)
            .Select(rating => $"{rating.Item1} {rating.Item2!.Value.ToString("0.##", CultureInfo.CurrentCulture)}").ToArray();
        return ratings.Length > 0 ? string.Join(" · ", ratings) : null;
    }
}
