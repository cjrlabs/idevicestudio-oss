using System.Runtime.InteropServices;
using IDeviceStudio.Native.Interop;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Native;

public enum DeviceActivationOutcome
{
    Activated,

    /// <summary>Apple's server asks for input (Activation Lock: Apple Account or device passcode).</summary>
    NeedsInput,

    Failed,
}

/// <param name="Outcome">Result.</param>
/// <param name="Detail">Step or server message for the log (no device identifiers).</param>
public sealed record DeviceActivationResult(DeviceActivationOutcome Outcome, string? Detail);

/// <summary>
/// Activates a device with Apple's activation server through libideviceactivation, like the setup assistant.
/// iOS 10+: mobileactivation session (DRM handshake → activation info → server → activation record → device).
/// Older: lockdownd's activation request. Activation Lock is never bypassed; such devices end in NeedsInput.
/// Our own code on the library API; the GPL tool ideviceactivation is neither shipped nor copied.
/// </summary>
public static class DeviceActivator
{
    public static DeviceActivationResult Activate(NativeDevice device, LockdownClient lockdown, string label)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(lockdown);

        var started = LibIMobileDevice.mobileactivation_client_start_service(device.Handle, out var probe, label);
        if (probe != 0)
        {
            _ = LibIMobileDevice.mobileactivation_client_free(probe);
        }

        return started != 0 || probe == 0 ? ActivateWithLockdown(lockdown) : ActivateWithSession(device, label);
    }

    /// <summary>
    /// mobileactivationd answers one command per connection and then closes it (iOS 12 and 16), so every step runs on
    /// a new connection.
    /// </summary>
    private static T WithClient<T>(NativeDevice device, string label, Func<nint, T> action, T unavailable)
    {
        if (LibIMobileDevice.mobileactivation_client_start_service(device.Handle, out var client, label) != 0 || client == 0)
        {
            return unavailable;
        }

        try
        {
            return action(client);
        }
        finally
        {
            _ = LibIMobileDevice.mobileactivation_client_free(client);
        }
    }

    private static DeviceActivationResult ActivateWithSession(NativeDevice device, string label)
    {
        nint blob = 0, handshakeRequest = 0, handshakeResponse = 0, handshakeFields = 0, info = 0, fields = 0, request = 0, response = 0;
        try
        {
            if (WithClient(device, label, c => LibIMobileDevice.mobileactivation_create_activation_session_info(c, out blob), -256) != 0 || blob == 0)
            {
                return Fail("session info");
            }

            if (LibIDeviceActivation.idevice_activation_drm_handshake_request_new(LibIDeviceActivation.ClientType.MobileActivation, out handshakeRequest) != 0)
            {
                return Fail("handshake request");
            }

            LibIDeviceActivation.idevice_activation_request_set_fields(handshakeRequest, blob);
            if (LibIDeviceActivation.idevice_activation_send_request(handshakeRequest, out handshakeResponse) != 0 || handshakeResponse == 0)
            {
                return Fail("handshake with Apple");
            }

            LibIDeviceActivation.idevice_activation_response_get_fields(handshakeResponse, out handshakeFields);
            if (handshakeFields == 0)
            {
                return Fail("handshake answer from Apple is empty");
            }

            var created = WithClient(device, label, c => LibIMobileDevice.mobileactivation_create_activation_info_with_session(c, handshakeFields, out info), -256);
            if (created != 0 || info == 0)
            {
                return Fail($"activation info from the device (mobileactivation error {created})");
            }

            if (LibIDeviceActivation.idevice_activation_request_new(LibIDeviceActivation.ClientType.MobileActivation, out request) != 0)
            {
                return Fail("activation request");
            }

            fields = LibPlist.plist_new_dict();
            _ = LibPlist.plist_dict_set_item(fields, "activation-info", info);
            info = 0; // owned by fields now
            LibIDeviceActivation.idevice_activation_request_set_fields(request, fields);
            if (LibIDeviceActivation.idevice_activation_send_request(request, out response) != 0 || response == 0)
            {
                return Fail("request to Apple");
            }

            return Complete(response, record =>
            {
                LibIDeviceActivation.idevice_activation_response_get_headers(response, out var headers);
                try
                {
                    return WithClient(device, label, c => LibIMobileDevice.mobileactivation_activate_with_session(c, record, headers), -256) == 0;
                }
                finally
                {
                    Free(headers);
                }
            });
        }
        finally
        {
            Free(blob);
            Free(handshakeFields);
            Free(info);
            Free(fields);
            if (handshakeRequest != 0)
            {
                LibIDeviceActivation.idevice_activation_request_free(handshakeRequest);
            }

            if (handshakeResponse != 0)
            {
                LibIDeviceActivation.idevice_activation_response_free(handshakeResponse);
            }

            if (request != 0)
            {
                LibIDeviceActivation.idevice_activation_request_free(request);
            }

            if (response != 0)
            {
                LibIDeviceActivation.idevice_activation_response_free(response);
            }
        }
    }

    private static DeviceActivationResult ActivateWithLockdown(LockdownClient lockdown)
    {
        nint request = 0, response = 0;
        try
        {
            if (LibIDeviceActivation.idevice_activation_request_new_from_lockdownd(LibIDeviceActivation.ClientType.ITunes, lockdown.Handle, out request) != 0)
            {
                return Fail("activation request (lockdown)");
            }

            if (LibIDeviceActivation.idevice_activation_send_request(request, out response) != 0 || response == 0)
            {
                return Fail("request to Apple");
            }

            var result = Complete(response, record => LibIMobileDevice.lockdownd_activate(lockdown.Handle, record) == LockdownError.Success);
            if (result.Outcome == DeviceActivationOutcome.Activated)
            {
                var flag = LibPlist.plist_new_bool(1);
                try
                {
                    _ = LibIMobileDevice.lockdownd_set_value(lockdown.Handle, null, "ActivationStateAcknowledged", flag);
                }
                finally
                {
                    Free(flag);
                }
            }

            return result;
        }
        finally
        {
            if (request != 0)
            {
                LibIDeviceActivation.idevice_activation_request_free(request);
            }

            if (response != 0)
            {
                LibIDeviceActivation.idevice_activation_response_free(response);
            }
        }
    }

    /// <summary>Evaluates Apple's answer and hands the activation record to the device.</summary>
    private static DeviceActivationResult Complete(nint response, Func<nint, bool> install)
    {
        if (LibIDeviceActivation.idevice_activation_response_has_errors(response) != 0)
        {
            return new DeviceActivationResult(DeviceActivationOutcome.Failed, ServerText(response) ?? "Apple's server reported an error");
        }

        LibIDeviceActivation.idevice_activation_response_get_activation_record(response, out var record);
        try
        {
            if (record != 0)
            {
                return install(record)
                    ? new DeviceActivationResult(DeviceActivationOutcome.Activated, null)
                    : Fail("installing the activation record");
            }
        }
        finally
        {
            Free(record);
        }

        if (LibIDeviceActivation.idevice_activation_response_is_activation_acknowledged(response) != 0)
        {
            return new DeviceActivationResult(DeviceActivationOutcome.Activated, "acknowledged");
        }

        return RequiresInput(response)
            ? new DeviceActivationResult(DeviceActivationOutcome.NeedsInput, ServerText(response))
            : new DeviceActivationResult(DeviceActivationOutcome.Failed, ServerText(response) ?? "no activation record");
    }

    private static bool RequiresInput(nint response)
    {
        LibIDeviceActivation.idevice_activation_response_get_fields(response, out var fields);
        try
        {
            if (fields == 0)
            {
                return false;
            }

            using var handle = new PlistSafeHandle(fields, ownsHandle: false);
            return PlistReader.Read(handle) is PlistDict dict
                && dict.Items.Keys.Any(key => LibIDeviceActivation.idevice_activation_response_field_requires_input(response, key) != 0);
        }
        finally
        {
            Free(fields);
        }
    }

    private static string? ServerText(nint response)
    {
        LibIDeviceActivation.idevice_activation_response_get_title(response, out var title);
        LibIDeviceActivation.idevice_activation_response_get_description(response, out var description);
        var text = string.Join(": ", new[] { Marshal.PtrToStringUTF8(title), Marshal.PtrToStringUTF8(description) }.Where(t => !string.IsNullOrWhiteSpace(t)));
        return text.Length > 0 ? text : null;
    }

    private static DeviceActivationResult Fail(string step) => new(DeviceActivationOutcome.Failed, "Failed: " + step);

    private static void Free(nint plist)
    {
        if (plist != 0)
        {
            LibPlist.plist_free(plist);
        }
    }
}
