using ArtifactVNManager.Core.Library;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class GameReleaseDateTests
{
    [Theory]
    [InlineData("2024", 2024)]
    [InlineData("2024-02", 2024)]
    [InlineData("2024-02-29", 2024)]
    [InlineData("2023-02-29", null)]
    [InlineData("2024-04-31", null)]
    [InlineData("2024/02/29", null)]
    [InlineData("0000", null)]
    [InlineData(null, null)]
    public void AcceptsValidPartialDatesAndRejectsInvalidCalendarDates(string? date, int? expectedYear)
    {
        Assert.Equal(expectedYear, GameReleaseDate.GetYear(date));
    }
}
