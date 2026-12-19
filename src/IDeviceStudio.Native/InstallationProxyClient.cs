using System.Runtime.InteropServices;
using IDeviceStudio.Native.Interop;
using IDeviceStudio.Native.Plist;

namespace IDeviceStudio.Native;

/// <summary>com.apple.mobile.installation_proxy: list, install and uninstall apps. Needs a trusted device.</summary>
public sealed class InstallationProxyClient : IDisposable
{
    public const string ServiceName = "com.apple.mobile.installation_proxy";

    private readonly InstProxySafeHandle _handle;

    private InstallationProxyClient(InstProxySafeHandle handle)
    {
        _handle = handle;
    }

    public static InstallationProxyClient Start(NativeDevice device, LockdownClient lockdown)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(lockdown);

        using var service = lockdown.StartService(ServiceName);
        var error = LibIMobileDevice.instproxy_client_new(device.Handle, service, out var client);
        if (error != InstProxyError.Success)
        {
            if (client != 0)
            {
                _ = LibIMobileDevice.instproxy_client_free(client);
            }

            throw new InstProxyException(error, "instproxy_client_new");
        }

        return new InstallationProxyClient(new InstProxySafeHandle(client, device.Handle));
    }

    /// <summary>Installed apps of <paramref name="applicationType"/> ("User", "System", "Any").</summary>
    /// <param name="applicationType">Filter.</param>
    /// <param name="attributes">Keys to return. Sizes (StaticDiskUsage, DynamicDiskUsage) only come when asked for.</param>
    public IReadOnlyList<PlistDict> Browse(string applicationType, IReadOnlyCollection<string> attributes)
    {
        ArgumentException.ThrowIfNullOrEmpty(applicationType);
        ArgumentNullException.ThrowIfNull(attributes);
        var options = LibPlist.plist_new_dict();
        try
        {
            _ = LibPlist.plist_dict_set_item(options, "ApplicationType", LibPlist.plist_new_string(applicationType));
            var list = LibPlist.plist_new_array();
            foreach (var attribute in attributes)
            {
                LibPlist.plist_array_append_item(list, LibPlist.plist_new_string(attribute));
            }

            _ = LibPlist.plist_dict_set_item(options, "ReturnAttributes", list);
            var error = LibIMobileDevice.instproxy_browse(_handle, options, out var result);
            using (result)
            {
                if (error != InstProxyError.Success)
                {
                    throw new InstProxyException(error, "instproxy_browse");
                }

                return result.IsInvalid || PlistReader.Read(result) is not PlistArray apps
                    ? []
                    : [.. apps.Items.OfType<PlistDict>()];
            }
        }
        finally
        {
            LibPlist.plist_free(options);
        }
    }

    /// <summary>Removes the app and its data. Blocks until the device reports completion.</summary>
    public void Uninstall(string bundleId)
    {
        ArgumentException.ThrowIfNullOrEmpty(bundleId);
        var error = LibIMobileDevice.instproxy_uninstall(_handle, bundleId, 0, 0, 0);
        if (error != InstProxyError.Success)
        {
            throw new InstProxyException(error, "instproxy_uninstall");
        }
    }

    /// <summary>
    /// Installs a package already uploaded via AFC and blocks until the device reports completion or an error.
    /// Uses the status callback: the synchronous call only returns the error number, not the device's reason.
    /// </summary>
    /// <param name="devicePath">AFC path, e.g. PublicStaging/app.ipa.</param>
    /// <param name="percent">Percent complete as the device reports it (status thread).</param>
    /// <param name="timeout">Gives up waiting after this long.</param>
    /// <exception cref="InstProxyException">The device rejected the package; the message carries its reason.</exception>
    public unsafe void Install(string devicePath, Action<int>? percent, TimeSpan timeout)
    {
        ArgumentException.ThrowIfNullOrEmpty(devicePath);
        var state = new InstallState(percent);
        var handle = GCHandle.Alloc(state);
        try
        {
            var error = LibIMobileDevice.instproxy_install(_handle, devicePath, 0, (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&OnStatus, GCHandle.ToIntPtr(handle));
            if (error != InstProxyError.Success)
            {
                throw new InstProxyException(error, "instproxy_install");
            }

            if (!state.Done.Wait(timeout))
            {
                throw new InstProxyException(InstProxyError.ReceiveTimeout, "instproxy_install (no completion)");
            }

            if (state.Error is { } failure)
            {
                throw new InstProxyException(failure, $"instproxy_install: {state.ErrorName} {state.ErrorDescription}".TrimEnd(), state.ErrorName, state.ErrorDescription);
            }
        }
        finally
        {
            // The status thread ends with the completion or error callback; after Done it no longer touches the state.
            if (state.Done.IsSet)
            {
                handle.Free();
            }
        }
    }

    private sealed class InstallState(Action<int>? percent)
    {
        public Action<int>? Percent { get; } = percent;

        public ManualResetEventSlim Done { get; } = new();

        public InstProxyError? Error { get; set; }

        public string? ErrorName { get; set; }

        public string? ErrorDescription { get; set; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnStatus(nint command, nint status, nint userData)
    {
        if (GCHandle.FromIntPtr(userData).Target is not InstallState state || state.Done.IsSet)
        {
            return;
        }

        try
        {
            var error = LibIMobileDevice.instproxy_status_get_error(status, out var name, out var description, out _);
            if (error != InstProxyError.Success)
            {
                state.ErrorName = Take(name);
                state.ErrorDescription = Take(description);
                state.Error = error;
                state.Done.Set();
                return;
            }

            Take(name);
            Take(description);
            LibIMobileDevice.instproxy_status_get_percent_complete(status, out var percent);
            if (percent >= 0)
            {
                state.Percent?.Invoke(percent);
            }

            LibIMobileDevice.instproxy_status_get_name(status, out var statusName);
            if (Take(statusName) == "Complete")
            {
                state.Done.Set();
            }
        }
#pragma warning disable CA1031 // nothing may escape into native code
        catch (Exception)
#pragma warning restore CA1031
        {
            state.Error = InstProxyError.UnknownError;
            state.Done.Set();
        }
    }

    private static string? Take(nint text)
    {
        if (text == 0)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringUTF8(text);
        }
        finally
        {
            LibPlist.plist_mem_free(text);
        }
    }

    public void Dispose() => _handle.Dispose();
}

/// <summary>com.apple.springboardservices: home screen icons.</summary>
public sealed class SpringBoardClient : IDisposable
{
    public const string ServiceName = "com.apple.springboardservices";

    private readonly SbServicesSafeHandle _handle;

    private SpringBoardClient(SbServicesSafeHandle handle)
    {
        _handle = handle;
    }

    public static SpringBoardClient Start(NativeDevice device, LockdownClient lockdown)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(lockdown);

        using var service = lockdown.StartService(ServiceName);
        var error = LibIMobileDevice.sbservices_client_new(device.Handle, service, out var client);
        if (error != SbServicesError.Success)
        {
            if (client != 0)
            {
                _ = LibIMobileDevice.sbservices_client_free(client);
            }

            throw new SbServicesException(error, "sbservices_client_new");
        }

        return new SpringBoardClient(new SbServicesSafeHandle(client, device.Handle));
    }

    /// <summary>Home screen layout: array of pages (dock first), each an array of icon dicts or folders (iconLists).</summary>
    public PlistArray? GetIconState()
    {
        var error = LibIMobileDevice.sbservices_get_icon_state(_handle, out var state, "2");
        using (state)
        {
            if (error != SbServicesError.Success)
            {
                throw new SbServicesException(error, "sbservices_get_icon_state");
            }

            return state.IsInvalid ? null : PlistReader.Read(state) as PlistArray;
        }
    }

    /// <summary>The app's home screen icon as PNG, or null when the device has none for it.</summary>
    public unsafe byte[]? GetIconPng(string bundleId)
    {
        ArgumentException.ThrowIfNullOrEmpty(bundleId);
        var error = LibIMobileDevice.sbservices_get_icon_pngdata(_handle, bundleId, out var data, out var size);
        try
        {
            if (error != SbServicesError.Success)
            {
                throw new SbServicesException(error, "sbservices_get_icon_pngdata");
            }

            return data == 0 || size == 0 ? null : new ReadOnlySpan<byte>((void*)data, checked((int)size)).ToArray();
        }
        finally
        {
            if (data != 0)
            {
                LibPlist.plist_mem_free(data);
            }
        }
    }

    public void Dispose() => _handle.Dispose();
}
