using IDeviceStudio.Core.Devices;

namespace IDeviceStudio.Core.Tests;

public sealed class SerialNumberDateTests
{
    // Synthetic serials: only the date positions matter.
    [Theory]
    [InlineData("XXXP5XXXXXXX", 2014, "2015-01-26")] // P = 2015 first half, week 5
    [InlineData("XXXQCXXXXXXX", 2014, "2015-08-31")] // Q = 2015 second half, C = 10th week of the half → week 36
    [InlineData("XXXCDXXXXXXX", 2019, "2020-03-09")] // C = 2010 or 2020: the release year picks 2020; D = week 11
    [InlineData("XX823XXXXXX", 2007, "2008-06-02")]  // 11 characters: 8 = 2008, week 23
    public void DecodesDate(string serial, int releaseYear, string expected)
        => Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), SerialNumberDate.TryDecode(serial, releaseYear));

    [Theory]
    [InlineData("XXXXXXXXXX")]   // 10 characters: random serial since 2021
    [InlineData("XXXPZXXXXXXX")] // Z is no week code
    [InlineData("XX899XXXXXX")]  // week 99
    public void ReturnsNullWithoutDate(string serial)
        => Assert.Null(SerialNumberDate.TryDecode(serial, 2015));

    [Fact]
    public void ReturnsNullWithoutReleaseYear()
        => Assert.Null(SerialNumberDate.TryDecode("XXXP5XXXXXXX", null));
}
