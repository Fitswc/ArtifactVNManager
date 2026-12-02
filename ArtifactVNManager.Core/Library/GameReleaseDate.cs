using System;
using System.Globalization;

namespace ArtifactVNManager.Core.Library;

public static class GameReleaseDate
{
    public static int? GetYear(string? value)
    {
        // VNDB can supply a year or month without a day. Only expand the value for validation.
        string? date = value?.Length switch
        {
            4 => value + "-01-01",
            7 => value + "-01",
            10 => value,
            _ => null
        };
        return DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed.Year : null;
    }
}
