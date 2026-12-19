using System.Runtime.InteropServices;

namespace IDeviceStudio.Native.Interop;

/// <summary>
/// Service start, generic service connection and AFC (lockdown.h, service.h, afc.h of the pinned
/// libimobiledevice commit fa0f791).
/// </summary>
internal static unsafe partial class LibIMobileDevice
{
    // --- lockdown.h: services ---

    /// <remarks>service: owned lockdownd_service_descriptor_t.</remarks>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial LockdownError lockdownd_start_service(LockdownSafeHandle client, string identifier, out ServiceDescriptorSafeHandle service);

    [LibraryImport(Name)]
    internal static partial LockdownError lockdownd_service_descriptor_free(nint service);

    // --- service.h ---

    [LibraryImport(Name)]
    internal static partial ServiceError service_client_new(IDeviceSafeHandle device, ServiceDescriptorSafeHandle service, out nint client);

    [LibraryImport(Name)]
    internal static partial ServiceError service_client_free(nint client);

    /// <remarks>timeout in milliseconds.</remarks>
    [LibraryImport(Name)]
    internal static partial ServiceError service_receive_with_timeout(ServiceClientSafeHandle client, byte* data, uint size, out uint received, uint timeout);

    // --- afc.h ---

    [LibraryImport(Name)]
    internal static partial AfcError afc_client_new(IDeviceSafeHandle device, ServiceDescriptorSafeHandle service, out nint client);

    [LibraryImport(Name)]
    internal static partial AfcError afc_client_free(nint client);

    /// <remarks>list: NULL-terminated char*[]; free with afc_dictionary_free.</remarks>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial AfcError afc_read_directory(AfcSafeHandle client, string path, out nint list);

    /// <remarks>info: NULL-terminated key/value char*[]; free with afc_dictionary_free.</remarks>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial AfcError afc_get_file_info(AfcSafeHandle client, string path, out nint info);

    [LibraryImport(Name)]
    internal static partial AfcError afc_dictionary_free(nint dictionary);

    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial AfcError afc_file_open(AfcSafeHandle client, string filename, AfcFileMode mode, out ulong handle);

    [LibraryImport(Name)]
    internal static partial AfcError afc_file_read(AfcSafeHandle client, ulong handle, byte* data, uint length, out uint bytesRead);

    [LibraryImport(Name)]
    internal static partial AfcError afc_file_close(AfcSafeHandle client, ulong handle);

    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial AfcError afc_remove_path(AfcSafeHandle client, string path);

    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial AfcError afc_remove_path_and_contents(AfcSafeHandle client, string path);

    /// <remarks>houseArrest stays owned by the caller and must outlive the AFC client.</remarks>
    [LibraryImport(Name)]
    internal static partial AfcError afc_client_new_from_house_arrest_client(HouseArrestSafeHandle houseArrest, out nint client);

    [LibraryImport(Name)]
    internal static partial HouseArrestError house_arrest_client_new(IDeviceSafeHandle device, ServiceDescriptorSafeHandle service, out nint client);

    [LibraryImport(Name)]
    internal static partial HouseArrestError house_arrest_client_free(nint client);

    /// <remarks>command: "VendDocuments" (Documents of apps with file sharing) or "VendContainer".</remarks>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial HouseArrestError house_arrest_send_command(HouseArrestSafeHandle client, string command, string appId);

    [LibraryImport(Name)]
    internal static partial HouseArrestError house_arrest_get_result(HouseArrestSafeHandle client, out PlistSafeHandle dict);

    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial AfcError afc_make_directory(AfcSafeHandle client, string path);

    [LibraryImport(Name)]
    internal static partial AfcError afc_file_write(AfcSafeHandle client, ulong handle, byte* data, uint length, out uint bytesWritten);

    [LibraryImport(Name)]
    internal static partial nint afc_strerror(AfcError error);

    /// <summary>Copies a NULL-terminated char*[] (UTF-8) and frees it with afc_dictionary_free.</summary>
    internal static List<string> TakeStringList(nint list)
    {
        var result = new List<string>();
        if (list == 0)
        {
            return result;
        }

        try
        {
            for (var p = (nint*)list; *p != 0; p++)
            {
                result.Add(Marshal.PtrToStringUTF8(*p) ?? string.Empty);
            }
        }
        finally
        {
            _ = afc_dictionary_free(list);
        }

        return result;
    }
}

/// <summary>afc_file_mode_t.</summary>
internal enum AfcFileMode
{
    ReadOnly = 1,

    /// <summary>AFC_FOPEN_WRONLY: write only, create, truncate.</summary>
    WriteOnly = 3,
}

/// <summary>syslog_relay.h.</summary>
internal static unsafe partial class LibIMobileDevice
{
    [LibraryImport(Name)]
    internal static partial SyslogRelayError syslog_relay_client_new(IDeviceSafeHandle device, ServiceDescriptorSafeHandle service, out nint client);

    [LibraryImport(Name)]
    internal static partial SyslogRelayError syslog_relay_client_free(nint client);

    /// <remarks>timeout in milliseconds.</remarks>
    [LibraryImport(Name)]
    internal static partial SyslogRelayError syslog_relay_receive_with_timeout(SyslogRelaySafeHandle client, byte* data, uint size, out uint received, uint timeout);
}

/// <summary>diagnostics_relay.h: diagnostics and MobileGestalt queries.</summary>
internal static unsafe partial class LibIMobileDevice
{
    /// <remarks>type: "All", "WiFi", "GasGauge", "NAND".</remarks>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial DiagnosticsRelayError diagnostics_relay_request_diagnostics(DiagnosticsRelaySafeHandle client, string type, out PlistSafeHandle diagnostics);

    /// <remarks>keys: plist array of strings (not consumed).</remarks>
    [LibraryImport(Name)]
    internal static partial DiagnosticsRelayError diagnostics_relay_query_mobilegestalt(DiagnosticsRelaySafeHandle client, nint keys, out PlistSafeHandle result);
}

/// <summary>installation_proxy.h and sbservices.h: apps and their icons.</summary>
internal static unsafe partial class LibIMobileDevice
{
    [LibraryImport(Name)]
    internal static partial InstProxyError instproxy_client_new(IDeviceSafeHandle device, ServiceDescriptorSafeHandle service, out nint client);

    [LibraryImport(Name)]
    internal static partial InstProxyError instproxy_client_free(nint client);

    /// <remarks>clientOptions: dict (not consumed); result: array of app dicts.</remarks>
    [LibraryImport(Name)]
    internal static partial InstProxyError instproxy_browse(InstProxySafeHandle client, nint clientOptions, out PlistSafeHandle result);

    /// <remarks>statusCallback 0: synchronous, returns when the device reports completion or an error.</remarks>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial InstProxyError instproxy_uninstall(InstProxySafeHandle client, string appId, nint clientOptions, nint statusCallback, nint userData);

    /// <remarks>packagePath: path on the device (AFC, e.g. PublicStaging/x.ipa). statusCallback 0: synchronous.</remarks>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial InstProxyError instproxy_install(InstProxySafeHandle client, string packagePath, nint clientOptions, nint statusCallback, nint userData);

    /// <remarks>name, description: malloc'd (free with plist_mem_free); each may be 0.</remarks>
    [LibraryImport(Name)]
    internal static partial InstProxyError instproxy_status_get_error(nint status, out nint name, out nint description, out ulong code);

    [LibraryImport(Name)]
    internal static partial void instproxy_status_get_name(nint status, out nint name);

    [LibraryImport(Name)]
    internal static partial void instproxy_status_get_percent_complete(nint status, out int percent);

    [LibraryImport(Name)]
    internal static partial SbServicesError sbservices_client_new(IDeviceSafeHandle device, ServiceDescriptorSafeHandle service, out nint client);

    [LibraryImport(Name)]
    internal static partial SbServicesError sbservices_client_free(nint client);

    /// <remarks>formatVersion: "2" returns the iOS 4+ layout (pages of icon dicts and folders).</remarks>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial SbServicesError sbservices_get_icon_state(SbServicesSafeHandle client, out PlistSafeHandle state, string formatVersion);

    /// <remarks>pngData: malloc'd (same CRT as libplist, free with plist_mem_free).</remarks>
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial SbServicesError sbservices_get_icon_pngdata(SbServicesSafeHandle client, string bundleId, out nint pngData, out ulong size);
}

/// <summary>property_list_service.h: length-prefixed plist messages (MCInstall …).</summary>
internal static unsafe partial class LibIMobileDevice
{
    [LibraryImport(Name)]
    internal static partial PropertyListServiceError property_list_service_client_new(IDeviceSafeHandle device, ServiceDescriptorSafeHandle service, out nint client);

    [LibraryImport(Name)]
    internal static partial PropertyListServiceError property_list_service_client_free(nint client);

    [LibraryImport(Name)]
    internal static partial PropertyListServiceError property_list_service_send_xml_plist(PropertyListServiceSafeHandle client, nint plist);

    /// <remarks>timeout in milliseconds.</remarks>
    [LibraryImport(Name)]
    internal static partial PropertyListServiceError property_list_service_receive_plist_with_timeout(PropertyListServiceSafeHandle client, out PlistSafeHandle plist, uint timeout);
}
