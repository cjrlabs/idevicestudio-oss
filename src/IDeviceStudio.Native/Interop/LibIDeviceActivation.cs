using System.Runtime.InteropServices;

namespace IDeviceStudio.Native.Interop;

/// <summary>libideviceactivation (LGPL-2.1, linked dynamically). Plists returned by the getters are copies: free them.</summary>
internal static unsafe partial class LibIDeviceActivation
{
    internal const string Name = "libideviceactivation-1.0";

    internal enum ClientType
    {
        MobileActivation = 0,
        ITunes = 1,
    }

    [LibraryImport(Name)]
    internal static partial int idevice_activation_request_new(ClientType type, out nint request);

    [LibraryImport(Name)]
    internal static partial int idevice_activation_request_new_from_lockdownd(ClientType type, LockdownSafeHandle lockdown, out nint request);

    [LibraryImport(Name)]
    internal static partial int idevice_activation_drm_handshake_request_new(ClientType type, out nint request);

    [LibraryImport(Name)]
    internal static partial void idevice_activation_request_free(nint request);

    /// <summary>Merges copies of the items; the caller keeps <paramref name="fields"/>.</summary>
    [LibraryImport(Name)]
    internal static partial void idevice_activation_request_set_fields(nint request, nint fields);

    [LibraryImport(Name)]
    internal static partial int idevice_activation_send_request(nint request, out nint response);

    [LibraryImport(Name)]
    internal static partial void idevice_activation_response_free(nint response);

    [LibraryImport(Name)]
    internal static partial void idevice_activation_response_get_fields(nint response, out nint fields);

    [LibraryImport(Name)]
    internal static partial void idevice_activation_response_get_activation_record(nint response, out nint record);

    [LibraryImport(Name)]
    internal static partial void idevice_activation_response_get_headers(nint response, out nint headers);

    /// <summary>Borrowed string (owned by the response).</summary>
    [LibraryImport(Name)]
    internal static partial void idevice_activation_response_get_title(nint response, out nint title);

    /// <summary>Borrowed string (owned by the response).</summary>
    [LibraryImport(Name)]
    internal static partial void idevice_activation_response_get_description(nint response, out nint description);

    [LibraryImport(Name)]
    internal static partial int idevice_activation_response_is_activation_acknowledged(nint response);

    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int idevice_activation_response_field_requires_input(nint response, string key);

    [LibraryImport(Name)]
    internal static partial int idevice_activation_response_has_errors(nint response);
}

/// <summary>mobileactivation.h (iOS 10+; earlier devices activate through lockdownd).</summary>
internal static unsafe partial class LibIMobileDevice
{
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int mobileactivation_client_start_service(IDeviceSafeHandle device, out nint client, string label);

    [LibraryImport(Name)]
    internal static partial int mobileactivation_client_free(nint client);

    [LibraryImport(Name)]
    internal static partial int mobileactivation_create_activation_session_info(nint client, out nint blob);

    [LibraryImport(Name)]
    internal static partial int mobileactivation_create_activation_info_with_session(nint client, nint handshakeResponse, out nint info);

    [LibraryImport(Name)]
    internal static partial int mobileactivation_activate_with_session(nint client, nint activationRecord, nint headers);

    [LibraryImport(Name)]
    internal static partial LockdownError lockdownd_activate(LockdownSafeHandle client, nint activationRecord);

    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial LockdownError lockdownd_set_value(LockdownSafeHandle client, string? domain, string key, nint value);
}
