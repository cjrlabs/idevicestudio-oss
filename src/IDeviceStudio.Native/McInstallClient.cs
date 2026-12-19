using IDeviceStudio.Native.Interop;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Native;

/// <summary>An installed configuration profile, as GetProfileList reports it.</summary>
/// <param name="Identifier">PayloadIdentifier.</param>
/// <param name="DisplayName">PayloadDisplayName.</param>
/// <param name="Uuid">PayloadUUID (needed for removal).</param>
/// <param name="Version">PayloadVersion.</param>
/// <param name="RemovalDate">iOS removes the profile on its own at this time.</param>
public sealed record InstalledProfile(string Identifier, string? DisplayName, string? Uuid, long Version, DateTimeOffset? RemovalDate);

/// <summary>
/// com.apple.mobile.MCInstall (not wrapped by libimobiledevice): list, install and remove configuration profiles.
/// On unsupervised devices InstallProfile only stages the profile; the user installs it in Settings.
/// Protocol after pymobiledevice3's mobile_config.
/// </summary>
public sealed class McInstallClient : IDisposable
{
    public const string ServiceName = "com.apple.mobile.MCInstall";

    private const uint TimeoutMs = 30_000;

    private readonly PropertyListServiceSafeHandle _handle;

    private McInstallClient(PropertyListServiceSafeHandle handle)
    {
        _handle = handle;
    }

    public static McInstallClient Start(NativeDevice device, LockdownClient lockdown)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(lockdown);

        using var service = lockdown.StartService(ServiceName);
        var error = LibIMobileDevice.property_list_service_client_new(device.Handle, service, out var client);
        if (error != PropertyListServiceError.Success)
        {
            if (client != 0)
            {
                _ = LibIMobileDevice.property_list_service_client_free(client);
            }

            throw new McInstallException("property_list_service_client_new failed", error);
        }

        return new McInstallClient(new PropertyListServiceSafeHandle(client, device.Handle));
    }

    /// <summary>Introduces the host; the device answers with its MCInstall state.</summary>
    public PlistDict Hello() => Request(Dict(("RequestType", new PlistString("HelloHostIdentifier"))));

    public void Flush() => Request(Dict(("RequestType", new PlistString("Flush"))));

    public IReadOnlyList<InstalledProfile> GetProfileList()
    {
        var answer = Request(Dict(("RequestType", new PlistString("GetProfileList"))));
        var metadata = answer["ProfileMetadata"] as PlistDict;
        IEnumerable<string> order = (answer["OrderedIdentifiers"] as PlistArray)?.Items.OfType<PlistString>().Select(s => s.Value) ?? (IEnumerable<string>?)metadata?.Items.Keys ?? [];
        var list = new List<InstalledProfile>();
        foreach (var id in order)
        {
            var meta = metadata?[id] as PlistDict;
            list.Add(new InstalledProfile(
                id,
                meta?.GetString("PayloadDisplayName"),
                meta?.GetString("PayloadUUID"),
                meta?.GetInt64("PayloadVersion") ?? 1,
                meta?["PayloadRemovalDate"] is PlistDate date ? date.Value : null));
        }

        return list;
    }

    /// <summary>
    /// Stores the .mobileconfig on the device; the user installs it under Settings → Profile Downloaded. The way for
    /// unsupervised devices (InstallProfile answers "Invalid Profile" there on iOS 18).
    /// </summary>
    public void StoreProfile(ReadOnlyMemory<byte> profile)
        => Request(Dict(("RequestType", new PlistString("StoreProfile")), ("ProfileData", new PlistData(profile)), ("Purpose", new PlistString("PostSetupInstallation"))));

    /// <summary>Hands the .mobileconfig to the device. Unsupervised: it appears under Settings → Profile Downloaded.</summary>
    public void InstallProfile(ReadOnlyMemory<byte> profile)
        => Request(Dict(("RequestType", new PlistString("InstallProfile")), ("Payload", new PlistData(profile))));

    public void RemoveProfile(InstalledProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        // The device expects a small profile stub that names the profile to remove.
        var stub = Dict(
            ("PayloadType", new PlistString("Configuration")),
            ("PayloadIdentifier", new PlistString(profile.Identifier)),
            ("PayloadUUID", new PlistString(profile.Uuid ?? string.Empty)),
            ("PayloadVersion", new PlistInteger(profile.Version)));
        Request(Dict(("RequestType", new PlistString("RemoveProfile")), ("ProfileIdentifier", new PlistData(ToXml(stub)))));
    }

    /// <summary>
    /// Erases all content and settings; the device shows "Resetting iPhone" and restarts into setup with the installed
    /// iOS. Works on unsupervised devices (iPhone XR, iOS 18). Send it on a fresh connection: after
    /// HelloHostIdentifier the device never answered and did not erase. The flags go as integers (as go-ios sends
    /// them). The device may drop the connection before it answers; that counts as accepted.
    /// </summary>
    /// <param name="preserveDataPlan">Keep eSIM plans.</param>
    /// <param name="disallowProximitySetup">Prevent "Quick Start" from another device during setup.</param>
    public void EraseDevice(bool preserveDataPlan, bool disallowProximitySetup)
    {
        try
        {
            Request(Dict(
                ("RequestType", new PlistString("EraseDevice")),
                ("PreserveDataPlan", new PlistInteger(preserveDataPlan ? 1 : 0)),
                ("DisallowProximitySetup", new PlistInteger(disallowProximitySetup ? 1 : 0))));
        }
        catch (McInstallException ex) when (ex.DeviceError is null && ex.Transport is PropertyListServiceError.MuxError or PropertyListServiceError.NotEnoughData)
        {
            // The device is already wiping and closed the connection.
        }
    }

    public void Dispose() => _handle.Dispose();

    private PlistDict Request(PlistDict request)
    {
        var node = PlistWriter.Write(request);
        try
        {
            var sent = LibIMobileDevice.property_list_service_send_xml_plist(_handle, node);
            if (sent != PropertyListServiceError.Success)
            {
                throw new McInstallException("MCInstall send failed", sent);
            }
        }
        finally
        {
            LibPlist.plist_free(node);
        }

        var received = LibIMobileDevice.property_list_service_receive_plist_with_timeout(_handle, out var answer, TimeoutMs);
        using (answer)
        {
            if (received != PropertyListServiceError.Success || answer.IsInvalid || PlistReader.Read(answer) is not PlistDict dict)
            {
                throw new McInstallException("MCInstall receive failed", received);
            }

            if (dict.GetString("Status") != "Acknowledged")
            {
                var chain = (dict["ErrorChain"] as PlistArray)?.Items.OfType<PlistDict>()
                    .Select(e => e.GetString("USEnglishDescription") ?? e.GetString("LocalizedDescription"))
                    .OfType<string>()
                    .ToList();
                var description = chain is { Count: > 0 } ? string.Join(" → ", chain) : dict.GetString("Status");
                throw new McInstallException("MCInstall request refused", deviceError: description);
            }

            return dict;
        }
    }

    private static byte[] ToXml(PlistDict dict)
    {
        var node = PlistWriter.Write(dict);
        try
        {
            if (LibPlist.plist_to_xml(node, out var xml, out var length) != LibPlist.PlistError.Success || xml == 0)
            {
                throw new McInstallException("plist_to_xml failed");
            }

            try
            {
                unsafe
                {
                    return new ReadOnlySpan<byte>((void*)xml, checked((int)length)).ToArray();
                }
            }
            finally
            {
                LibPlist.plist_mem_free(xml);
            }
        }
        finally
        {
            LibPlist.plist_free(node);
        }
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
