using IDeviceStudio.Devices.Profiles;

namespace IDeviceStudio.Devices.Tests;

public sealed class UpdateBlockTests
{
    [Theory]
    [InlineData("com.apple.tvos.developersoftware", true)]
    [InlineData("com.apple.ios.developersoftware", true)]
    [InlineData("com.apple.ios.betasoftware", true)]
    [InlineData("com.apple.seed.profile", true)]
    [InlineData("com.example.vpn", false)]
    [InlineData("com.example.developersoftware", false)]
    [InlineData("com.apple.mdm", false)]
    public void RecognizesBetaSoftwareProfiles(string identifier, bool expected)
        => Assert.Equal(expected, McInstallUpdateBlockService.IsUpdateBlock(identifier));
}
