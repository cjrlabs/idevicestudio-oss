using System.IO.Compression;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Devices.Drivers;

/// <summary>An Apple Mobile Device Support installer listed in Apple's update catalog.</summary>
public sealed record AmdsPackage(string ProductId, DateTimeOffset PostDate, Uri Url, long Size);

/// <summary>
/// Resolves the standalone AppleMobileDeviceSupport64.msi from Apple's Windows software update
/// catalog (the one Apple Software Update uses). No hardcoded download URL.
/// </summary>
public static class AppleDriverCatalog
{
    public static readonly Uri CatalogUrl = new("https://swscan.apple.com/content/catalogs/others/index-windows-1.sucatalog.gz");

    private const string MsiName = "/AppleMobileDeviceSupport64.msi";
    private const long MaxCatalogBytes = 32 * 1024 * 1024;

    public static async Task<AmdsPackage> ResolveLatestAsync(HttpClient http, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);

        using var response = await http.GetAsync(CatalogUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var buffer = new MemoryStream();
        var gzip = new GZipStream(await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), CompressionMode.Decompress);
        await using (gzip.ConfigureAwait(false))
        {
            await gzip.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (buffer.Length > MaxCatalogBytes)
            {
                throw new InvalidDataException("Catalog too large.");
            }
        }

        return FindLatest(PlistParser.Parse(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
    }

    /// <summary>Picks the newest product (by PostDate) that ships AppleMobileDeviceSupport64.msi.</summary>
    public static AmdsPackage FindLatest(PlistValue catalog)
    {
        if (catalog is not PlistDict root || root["Products"] is not PlistDict products)
        {
            throw new InvalidDataException("Catalog has no Products.");
        }

        AmdsPackage? best = null;
        foreach (var (productId, value) in products.Items)
        {
            if (value is not PlistDict product
                || product["PostDate"] is not PlistDate postDate
                || product["Packages"] is not PlistArray packages)
            {
                continue;
            }

            foreach (var item in packages.Items)
            {
                if (item is not PlistDict package
                    || package.GetString("URL") is not { } url
                    || !url.EndsWith(MsiName, StringComparison.OrdinalIgnoreCase)
                    || package.GetInt64("Size") is not { } size
                    || ToHttps(url) is not { } uri)
                {
                    continue;
                }

                if (best is null || postDate.Value > best.PostDate)
                {
                    best = new AmdsPackage(productId, postDate.Value, uri, size);
                }
            }
        }

        return best ?? throw new InvalidDataException("No AppleMobileDeviceSupport64.msi in catalog.");
    }

    /// <summary>The catalog lists http:// URLs; only Apple hosts are accepted, always over https.</summary>
    private static Uri? ToHttps(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !uri.Host.EndsWith(".apple.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
    }
}
