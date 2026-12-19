namespace IDeviceStudio.Firmware.Tests;

public sealed class IpswMeCatalogTests
{
    [Theory]
    [InlineData("https://updates.cdn-apple.com/a/iPhone.ipsw", true)]
    [InlineData("http://appldnld.apple.com/ios11.3/iPhone.ipsw", true)]
    [InlineData("https://apple.com/x.ipsw", true)]
    [InlineData("https://evil-apple.com/x.ipsw", false)]
    [InlineData("https://apple.com.evil.net/x.ipsw", false)]
    [InlineData("ftp://updates.cdn-apple.com/x.ipsw", false)]
    [InlineData("https://cdn-apple.com.evil.net/x.ipsw", false)]
    [InlineData("https://evilcdn-apple.com/x.ipsw", false)]
    public void Only_apple_hosts(string url, bool allowed) => Assert.Equal(allowed, IpswMeCatalog.IsAppleDownload(new Uri(url)));

    [Fact]
    public void Map_skips_foreign_urls_and_sorts_newest_first()
    {
        var dto = new IpswMeCatalog.DeviceDto("iPhone 8 (Global)", "iPhone10,1", 0x8015, 2,
        [
            new("16.7.15", "20H380", null, "AB", 1, "https://updates.cdn-apple.com/old.ipsw", DateTimeOffset.Parse("2026-01-01T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture), false),
            new("16.7.16", "20H392", null, "CD", 2, "https://updates.cdn-apple.com/new.ipsw", DateTimeOffset.Parse("2026-05-11T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture), true),
            new("16.0", "20A1", null, null, 3, "https://mirror.example.com/x.ipsw", null, false),
            new(null, "20A2", null, null, 3, "https://updates.cdn-apple.com/y.ipsw", null, false),
        ]);

        var result = IpswMeCatalog.Map("iPhone10,1", dto);

        Assert.Equal(0x8015u, result.ChipId);
        Assert.Equal(["16.7.16", "16.7.15"], result.Firmwares.Select(f => f.Version));
        Assert.True(result.Firmwares[0].ListedAsSigned);
        Assert.Equal("cd", result.Firmwares[0].Sha256);
    }
}
