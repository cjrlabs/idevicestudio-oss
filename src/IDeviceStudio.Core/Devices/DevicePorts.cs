namespace IDeviceStudio.Core.Devices;

/// <summary>Port facts that follow from the model alone.</summary>
public static class DevicePorts
{
    /// <summary>
    /// 30-pin dock connector: iPhone up to 4S (iPhone1,1–iPhone4,1), iPad 1–3 (iPad1,x, iPad2,1–2,4, iPad3,1–3,3),
    /// iPod touch 1–4 (iPod1,1–iPod4,1). iPad mini 1 (iPad2,5–2,7) already has Lightning.
    /// </summary>
    public static bool HasDockConnector(string? productType)
    {
        if (productType is null || !TrySplit(productType, out var family, out var major, out var minor))
        {
            return false;
        }

        return family switch
        {
            "iPhone" => major <= 4,
            "iPod" => major <= 4,
            "iPad" => major == 1 || (major == 2 && minor <= 4) || (major == 3 && minor <= 3),
            _ => false,
        };
    }

    private static bool TrySplit(string productType, out string family, out int major, out int minor)
    {
        family = string.Empty;
        major = minor = 0;
        var digit = productType.AsSpan().IndexOfAnyInRange('0', '9');
        var comma = productType.IndexOf(',', StringComparison.Ordinal);
        if (digit <= 0 || comma <= digit)
        {
            return false;
        }

        family = productType[..digit];
        return int.TryParse(productType.AsSpan(digit, comma - digit), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out major)
            && int.TryParse(productType.AsSpan(comma + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out minor);
    }
}
