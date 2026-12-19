using System.Globalization;
using IDeviceStudio.Core.Profiles;

namespace IDeviceStudio.Core.Tests;

public sealed class UpdateBlockGuideTests
{
    [Theory]
    [InlineData("de-DE", "https://idevicestudio.com/de/updates-stoppen/")]
    [InlineData("de-AT", "https://idevicestudio.com/de/updates-stoppen/")]
    [InlineData("en-US", "https://idevicestudio.com/block-updates/")]
    [InlineData("fr-FR", "https://idevicestudio.com/block-updates/")]
    public void PageFollowsUiLanguage(string culture, string expected)
        => Assert.Equal(expected, UpdateBlockGuide.PageFor(CultureInfo.GetCultureInfo(culture)).AbsoluteUri);
}
