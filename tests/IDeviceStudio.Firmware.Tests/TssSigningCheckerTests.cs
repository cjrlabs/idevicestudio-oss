using IDeviceStudio.Core.Firmware;

namespace IDeviceStudio.Firmware.Tests;

public sealed class TssSigningCheckerTests
{
    [Fact]
    public void Success_with_ticket_is_signed()
    {
        var result = TssSigningChecker.ParseResponse("STATUS=0&MESSAGE=SUCCESS&REQUEST_STRING=<plist><dict><key>ApImg4Ticket</key><data>AA==</data></dict></plist>");
        Assert.Equal(SigningState.ConfirmedSigned, result.State);
    }

    [Fact]
    public void Img3_ticket_is_signed()
    {
        var result = TssSigningChecker.ParseResponse("STATUS=0&MESSAGE=SUCCESS&REQUEST_STRING=<plist><dict><key>APTicket</key><data>AA==</data></dict></plist>");
        Assert.Equal(SigningState.ConfirmedSigned, result.State);
    }

    [Fact]
    public void Status_94_is_not_signed()
    {
        var result = TssSigningChecker.ParseResponse("STATUS=94&MESSAGE=This device isn't eligible for the requested build.");
        Assert.Equal(SigningState.ConfirmedNotSigned, result.State);
        Assert.Equal("This device isn't eligible for the requested build.", result.Detail);
    }

    [Fact]
    public void Success_without_ticket_is_unknown()
        => Assert.Equal(SigningState.Unknown, TssSigningChecker.ParseResponse("STATUS=0&MESSAGE=SUCCESS&REQUEST_STRING=<plist><dict/></plist>").State);

    [Theory]
    [InlineData("STATUS=100&MESSAGE=Internal error")]
    [InlineData("<html>Bad gateway</html>")]
    [InlineData("")]
    public void Other_answers_are_unknown(string body)
        => Assert.Equal(SigningState.Unknown, TssSigningChecker.ParseResponse(body).State);

    [Theory]
    [InlineData(0x8950u, false)] // A6, iPhone 5
    [InlineData(0x8930u, false)] // A4
    [InlineData(0x8960u, true)] // A7
    [InlineData(0x7000u, true)] // A8
    [InlineData(0x8015u, true)] // A11
    [InlineData(0x8120u, true)] // A16
    public void Img4_from_A7_on(uint chip, bool img4) => Assert.Equal(img4, TssSigningChecker.UsesImg4(chip));

    [Theory]
    [InlineData(0x7000u, 20)]
    [InlineData(0x8015u, 20)]
    [InlineData(0x8020u, 32)] // A12
    [InlineData(0x8103u, 32)] // M1
    [InlineData(0x6000u, 32)] // M1 Pro
    public void Nonce_length_by_chip(uint chip, int length) => Assert.Equal(length, TssSigningChecker.ApNonceLength(chip));

    [Fact]
    public void Random_device_has_no_fixed_values()
    {
        var a = TssSigningChecker.RandomDevice(0x8015, 2);
        var b = TssSigningChecker.RandomDevice(0x8015, 2);
        Assert.NotEqual(a.Ecid, b.Ecid);
        Assert.NotEqual(a.ApNonce, b.ApNonce);
        Assert.InRange(a.Ecid, 0x1_0000_0000UL, 0x10_0000_0000_0000UL);
        Assert.Equal(20, a.ApNonce.Length);
    }

    [Fact]
    public void Pinned_apple_root_loads() => Assert.Equal(AppleTssHttp.RootSha256, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(LoadRootBytes())));

    private static byte[] LoadRootBytes()
    {
        using var stream = typeof(AppleTssHttp).Assembly.GetManifestResourceStream("IDeviceStudio.Firmware.AppleIncRootCertificate.cer")!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
