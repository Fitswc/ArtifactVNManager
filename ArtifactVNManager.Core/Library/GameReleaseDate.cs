using System;
using System.Globalization;

namespace ArtifactVNManager.Core.Library;

public static class GameReleaseDate
{
    public static int? GetYear(string? value)
    {
        // VNDB can return a year or a year and month.
        string? format = value?.Length switch
        {
            4 => "yyyy",
            7 => "yyyy-MM",
            10 => "yyyy-MM-dd",
            _ => null
        };
        if (format is null)
            return null;

        return DateOnly.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed.Year : null;
    }
}
