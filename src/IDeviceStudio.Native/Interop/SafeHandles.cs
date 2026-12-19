using Microsoft.Win32.SafeHandles;

namespace IDeviceStudio.Native.Interop;

/// <summary>Owned plist_t.</summary>
internal sealed class PlistSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public PlistSafeHandle()
        : base(ownsHandle: true)
    {
    }

    /// <summary>Wraps a node; with ownsHandle false the caller frees it.</summary>
    internal PlistSafeHandle(nint node, bool ownsHandle)
        : base(ownsHandle)
    {
        SetHandle(node);
    }

    protected override bool ReleaseHandle()
    {
        LibPlist.plist_free(handle);
        return true;
    }
}

/// <summary>Owned idevice_t.</summary>
internal sealed class IDeviceSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public IDeviceSafeHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle()
        => LibIMobileDevice.idevice_free(handle) == IDeviceError.Success;
}

/// <summary>
/// Owned lockdownd_client_t. The client uses its idevice_t internally, so it keeps a reference on
/// the device handle and releases it only after the client is freed.
/// </summary>
internal sealed class LockdownSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly IDeviceSafeHandle? _device;

    public LockdownSafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal LockdownSafeHandle(nint client, IDeviceSafeHandle device)
        : base(ownsHandle: true)
    {
        var added = false;
        device.DangerousAddRef(ref added);
        _device = device;
        SetHandle(client);
    }

    protected override bool ReleaseHandle()
    {
        var error = LibIMobileDevice.lockdownd_client_free(handle);
        _device?.DangerousRelease();
        return error == LockdownError.Success;
    }
}

/// <summary>Owned diagnostics_relay_client_t; keeps a reference on its device handle like the lockdown handle.</summary>
internal sealed class DiagnosticsRelaySafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly IDeviceSafeHandle? _device;

    public DiagnosticsRelaySafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal DiagnosticsRelaySafeHandle(nint client, IDeviceSafeHandle device)
        : base(ownsHandle: true)
    {
        var added = false;
        device.DangerousAddRef(ref added);
        _device = device;
        SetHandle(client);
    }

    protected override bool ReleaseHandle()
    {
        // Polite end of the session; the device closes the service either way.
        _ = LibIMobileDevice.diagnostics_relay_goodbye(handle);
        var error = LibIMobileDevice.diagnostics_relay_client_free(handle);
        _device?.DangerousRelease();
        return error == DiagnosticsRelayError.Success;
    }
}

/// <summary>Owned lockdownd_service_descriptor_t (port + SSL flag of a started service).</summary>
internal sealed class ServiceDescriptorSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public ServiceDescriptorSafeHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle()
        => LibIMobileDevice.lockdownd_service_descriptor_free(handle) == LockdownError.Success;
}

/// <summary>Owned service_client_t; keeps a reference on its device handle.</summary>
internal sealed class ServiceClientSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly IDeviceSafeHandle? _device;

    public ServiceClientSafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal ServiceClientSafeHandle(nint client, IDeviceSafeHandle device)
        : base(ownsHandle: true)
    {
        var added = false;
        device.DangerousAddRef(ref added);
        _device = device;
        SetHandle(client);
    }

    protected override bool ReleaseHandle()
    {
        var error = LibIMobileDevice.service_client_free(handle);
        _device?.DangerousRelease();
        return error == ServiceError.Success;
    }
}

/// <summary>Owned afc_client_t; keeps a reference on its device handle.</summary>
internal sealed class AfcSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly IDeviceSafeHandle? _device;

    public AfcSafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal AfcSafeHandle(nint client, IDeviceSafeHandle device)
        : base(ownsHandle: true)
    {
        var added = false;
        device.DangerousAddRef(ref added);
        _device = device;
        SetHandle(client);
    }

    protected override bool ReleaseHandle()
    {
        var error = LibIMobileDevice.afc_client_free(handle);
        _device?.DangerousRelease();
        return error == AfcError.Success;
    }
}

/// <summary>Owned syslog_relay_client_t; keeps a reference on its device handle.</summary>
internal sealed class SyslogRelaySafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly IDeviceSafeHandle? _device;

    public SyslogRelaySafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal SyslogRelaySafeHandle(nint client, IDeviceSafeHandle device)
        : base(ownsHandle: true)
    {
        var added = false;
        device.DangerousAddRef(ref added);
        _device = device;
        SetHandle(client);
    }

    protected override bool ReleaseHandle()
    {
        var error = LibIMobileDevice.syslog_relay_client_free(handle);
        _device?.DangerousRelease();
        return error == SyslogRelayError.Success;
    }
}

/// <summary>Owned irecv_client_t.</summary>
internal sealed class RecoverySafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public RecoverySafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal RecoverySafeHandle(nint client)
        : base(ownsHandle: true)
    {
        SetHandle(client);
    }

    protected override bool ReleaseHandle()
        => LibIRecovery.irecv_close(handle) == RecoveryError.Success;
}

/// <summary>Owned instproxy_client_t; keeps a reference on its device handle.</summary>
internal sealed class InstProxySafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly IDeviceSafeHandle? _device;

    public InstProxySafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal InstProxySafeHandle(nint client, IDeviceSafeHandle device)
        : base(ownsHandle: true)
    {
        var added = false;
        device.DangerousAddRef(ref added);
        _device = device;
        SetHandle(client);
    }

    protected override bool ReleaseHandle()
    {
        var error = LibIMobileDevice.instproxy_client_free(handle);
        _device?.DangerousRelease();
        return error == InstProxyError.Success;
    }
}

/// <summary>Owned sbservices_client_t; keeps a reference on its device handle.</summary>
internal sealed class SbServicesSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly IDeviceSafeHandle? _device;

    public SbServicesSafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal SbServicesSafeHandle(nint client, IDeviceSafeHandle device)
        : base(ownsHandle: true)
    {
        var added = false;
        device.DangerousAddRef(ref added);
        _device = device;
        SetHandle(client);
    }

    protected override bool ReleaseHandle()
    {
        var error = LibIMobileDevice.sbservices_client_free(handle);
        _device?.DangerousRelease();
        return error == SbServicesError.Success;
    }
}

/// <summary>Owned house_arrest_client_t; keeps a reference on its device handle.</summary>
internal sealed class HouseArrestSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly IDeviceSafeHandle? _device;

    public HouseArrestSafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal HouseArrestSafeHandle(nint client, IDeviceSafeHandle device)
        : base(ownsHandle: true)
    {
        var added = false;
        device.DangerousAddRef(ref added);
        _device = device;
        SetHandle(client);
    }

    protected override bool ReleaseHandle()
    {
        var error = LibIMobileDevice.house_arrest_client_free(handle);
        _device?.DangerousRelease();
        return error == HouseArrestError.Success;
    }
}

/// <summary>Owned property_list_service_client_t; keeps a reference on its device handle.</summary>
internal sealed class PropertyListServiceSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private readonly IDeviceSafeHandle? _device;

    public PropertyListServiceSafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal PropertyListServiceSafeHandle(nint client, IDeviceSafeHandle device)
        : base(ownsHandle: true)
    {
        var added = false;
        device.DangerousAddRef(ref added);
        _device = device;
        SetHandle(client);
    }

    protected override bool ReleaseHandle()
    {
        var error = LibIMobileDevice.property_list_service_client_free(handle);
        _device?.DangerousRelease();
        return error == PropertyListServiceError.Success;
    }
}
