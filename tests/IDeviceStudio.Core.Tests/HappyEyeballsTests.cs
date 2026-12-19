using System.Net;
using IDeviceStudio.Core.Net;

namespace IDeviceStudio.Core.Tests;

public sealed class HappyEyeballsTests
{
    [Fact]
    public void Families_alternate_starting_with_the_resolver_preference()
    {
        IPAddress[] input = [IPAddress.Parse("2001:db8::1"), IPAddress.Parse("2001:db8::2"), IPAddress.Parse("192.0.2.1")];
        Assert.Equal(["2001:db8::1", "192.0.2.1", "2001:db8::2"], HappyEyeballs.Interleave(input).Select(a => a.ToString()));
    }

    [Fact]
    public void Single_family_keeps_order()
    {
        IPAddress[] input = [IPAddress.Parse("192.0.2.2"), IPAddress.Parse("192.0.2.1")];
        Assert.Equal(input, HappyEyeballs.Interleave(input));
    }

    [Fact]
    public void Empty_stays_empty() => Assert.Empty(HappyEyeballs.Interleave([]));
}
