using System;
using SUSModder.Services;
using Xunit;

namespace SUSModder.Tests.Services;

public class SeasonalTests
{
    [Theory]
    [InlineData(2026, 12, 20, false)]
    [InlineData(2026, 12, 21, true)]
    [InlineData(2026, 12, 25, true)]
    [InlineData(2026, 12, 31, true)]
    [InlineData(2027, 1, 1, true)]
    [InlineData(2027, 1, 2, false)]
    [InlineData(2027, 1, 21, false)]
    [InlineData(2027, 7, 25, false)]
    public void Christmas_window_is_21_Dec_to_1_Jan_inclusive(int y, int m, int d, bool expected) =>
        Assert.Equal(expected, Seasonal.IsChristmas(new DateTime(y, m, d, 23, 59, 59)));
}
