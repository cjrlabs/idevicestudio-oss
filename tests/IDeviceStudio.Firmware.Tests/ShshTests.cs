using System.Security.Cryptography;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Core.Firmware;

namespace IDeviceStudio.Firmware.Tests;

public sealed class ShshTests
{
    [Fact]
    public void Nonce_is_sha1_of_the_generator_up_to_A11()
    {
        var nonce = TssSigningChecker.NonceFromGenerator(0x1111111111111111, 0x8015);
#pragma warning disable CA5350 // reference value, as the device computes it
        Assert.Equal(SHA1.HashData(Enumerable.Repeat((byte)0x11, 8).ToArray()), nonce);
#pragma warning restore CA5350
    }

    [Fact]
    public void Nonce_is_truncated_sha384_from_A12()
    {
        var nonce = TssSigningChecker.NonceFromGenerator(0x1111111111111111, 0x8020);
        Assert.Equal(SHA384.HashData(Enumerable.Repeat((byte)0x11, 8).ToArray())[..32], nonce);
    }

    [Fact]
    public void Generator_bytes_are_little_endian()
    {
        var a = TssSigningChecker.NonceFromGenerator(0x0000000000000001, 0x8015);
#pragma warning disable CA5350
        Assert.Equal(SHA1.HashData([1, 0, 0, 0, 0, 0, 0, 0]), a);
#pragma warning restore CA5350
    }

    [Fact]
    public void File_name_follows_tss_saver()
    {
        var name = TssSigningChecker.BlobFileName(
            new ChipIdentity(1234567890123, 0x8015, 2, "D20AP"),
            "iPhone10,1",
            new FirmwareVersion { ProductType = "iPhone10,1", Version = "16.7.16", BuildId = "20H392", Url = new Uri("https://updates.cdn-apple.com/x.ipsw") },
            [0xAB, 0xCD]);
        Assert.Equal("1234567890123_iPhone10,1_d20ap_16.7.16-20H392_abcd.shsh2", name);
    }

    [Fact]
    public void Request_string_is_taken_raw()
    {
        // Base64 data contains '+' and '/', which must not be URL-decoded.
        const string plist = "<?xml version=\"1.0\"?><plist><dict><key>ApImg4Ticket</key><data>ab+c/d==</data></dict></plist>";
        Assert.Equal(plist, TssSigningChecker.ReadRequestString("STATUS=0&MESSAGE=SUCCESS&REQUEST_STRING=" + plist));
        Assert.Null(TssSigningChecker.ReadRequestString("STATUS=94&MESSAGE=nope"));
    }

    [Fact]
    public void Generator_is_added_to_the_ticket()
    {
        var blob = TssSigningChecker.AddGenerator("<plist><dict><key>ApImg4Ticket</key><data>AA==</data></dict></plist>", 0x1111111111111111);
        Assert.Equal("<plist><dict><key>ApImg4Ticket</key><data>AA==</data>\t<key>generator</key>\n\t<string>0x1111111111111111</string>\n</dict></plist>", blob);
    }

    [Fact]
    public async Task Img3_devices_are_not_supported()
    {
        using var http = new HttpClient();
        var checker = new TssSigningChecker(http, "test");
        var result = await checker.SaveAsync(
            new ChipIdentity(1, 0x8950, 0, null),
            "iPhone5,2",
            new FirmwareVersion { ProductType = "iPhone5,2", Version = "10.3.4", BuildId = "14G61", Url = new Uri("https://updates.cdn-apple.com/x.ipsw") },
            Path.GetTempPath(),
            TestContext.Current.CancellationToken);
        Assert.Equal(BlobOutcome.NotSupported, result.Outcome);
    }
}
