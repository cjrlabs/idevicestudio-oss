using IDeviceStudio.Devices.Apps;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Devices.Tests;

public sealed class AppMappingTests
{
    [Fact]
    public void Maps_name_version_and_sizes()
    {
        var app = InstallationProxyAppService.Map(Dict(
            ("CFBundleIdentifier", new PlistString("com.example.app")),
            ("CFBundleName", new PlistString("Example")),
            ("CFBundleDisplayName", new PlistString("Example App")),
            ("CFBundleShortVersionString", new PlistString("2.1")),
            ("StaticDiskUsage", new PlistInteger(145383424)),
            ("DynamicDiskUsage", new PlistInteger(21377024)),
            ("UIFileSharingEnabled", new PlistBoolean(true))));

        Assert.NotNull(app);
        Assert.Equal("Example App", app.Name);
        Assert.Equal("2.1", app.Version);
        Assert.Equal(145383424 + 21377024, app.TotalSize);
        Assert.True(app.SharesFiles);
    }

    [Fact]
    public void Falls_back_to_bundle_name_and_id()
    {
        Assert.Equal("Example", InstallationProxyAppService.Map(Dict(("CFBundleIdentifier", new PlistString("com.example.app")), ("CFBundleName", new PlistString("Example"))))!.Name);
        var bare = InstallationProxyAppService.Map(Dict(("CFBundleIdentifier", new PlistString("com.example.app"))))!;
        Assert.Equal("com.example.app", bare.Name);
        Assert.Null(bare.TotalSize);
        Assert.Null(InstallationProxyAppService.Map(Dict(("CFBundleName", new PlistString("x")))));
    }

    private static PlistDict Dict(params (string Key, PlistValue Value)[] items)
    {
        var dict = new OrderedDictionary<string, PlistValue>();
        foreach (var (key, value) in items)
        {
            dict.Add(key, value);
        }

        return new PlistDict(dict);
    }
}

public sealed class StuckInstallTests
{
    [Fact]
    public void Finds_icons_without_an_installed_app()
    {
        var state = new PlistArray([
            Page(Icon(("bundleIdentifier", "com.apple.mobilesafari"), ("displayIdentifier", "com.apple.mobilesafari"), ("displayName", "Safari"))),
            Page(
                Icon(("displayIdentifier", "AirHockeyPro"), ("displayName", "Air Hockey")),
                Icon(("displayIdentifier", "com.apple.webapp-1234"), ("displayName", "Bookmark")),
                Folder(Page(Icon(("bundleIdentifier", "com.example.gone"), ("displayIdentifier", "com.example.gone"), ("displayName", "Gone"))))),
        ]);

        var stuck = InstallationProxyAppService.FindStuck(state, new HashSet<string> { "com.apple.mobilesafari" });

        Assert.Equal(["AirHockeyPro", "com.example.gone"], stuck.Select(s => s.Identifier));
        Assert.Equal("Air Hockey", stuck[0].Name);
    }

    private static PlistArray Page(params PlistValue[] icons) => new([.. icons]);

    private static PlistDict Folder(PlistArray page)
    {
        var dict = new OrderedDictionary<string, PlistValue> { ["displayName"] = new PlistString("Folder"), ["iconLists"] = new PlistArray([page]) };
        return new PlistDict(dict);
    }

    private static PlistDict Icon(params (string Key, string Value)[] items)
    {
        var dict = new OrderedDictionary<string, PlistValue>();
        foreach (var (key, value) in items)
        {
            dict.Add(key, new PlistString(value));
        }

        return new PlistDict(dict);
    }
}
