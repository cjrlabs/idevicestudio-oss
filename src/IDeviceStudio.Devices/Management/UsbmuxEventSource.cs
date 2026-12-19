using IDeviceStudio.Core.Devices;
using IDeviceStudio.Native;

namespace IDeviceStudio.Devices.Management;

/// <summary>
/// usbmuxd events via <see cref="DeviceEventWatcher"/>, plus a periodic check against usbmuxd's device list:
/// on Windows a detach or attach event sometimes never arrives (seen during the full test with old and new
/// devices), which left a row for a device that was long unplugged.
/// </summary>
internal sealed class UsbmuxEventSource : IDeviceEventSource
{
    /// <summary>How often the list is compared; a device must be missing twice in a row to count as gone.</summary>
    internal static readonly TimeSpan ReconcileInterval = TimeSpan.FromSeconds(4);

    private readonly DeviceEventWatcher _watcher = DeviceEventWatcher.Create();
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DeviceConnection> _attached = new(StringComparer.Ordinal);
    private readonly HashSet<string> _missingOnce = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();

    public UsbmuxEventSource()
    {
        _watcher.DeviceChanged += OnDeviceChanged;
    }

    public event Action<DeviceEvent>? EventReceived;

    public event EventHandler<Exception>? HandlerFailed
    {
        add => _watcher.HandlerFailed += value;
        remove => _watcher.HandlerFailed -= value;
    }

    public void Start()
    {
        _watcher.Start();
        _ = ReconcileLoopAsync(_stop.Token);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _watcher.Dispose();
        _stop.Dispose();
    }

    private void OnDeviceChanged(object? sender, DeviceEventArgs e)
    {
        var kind = e.Type switch
        {
            DeviceEventType.Added => AttachEvent.Added,
            DeviceEventType.Removed => AttachEvent.Removed,
            _ => AttachEvent.Paired,
        };
        var connection = e.Connection == ConnectionType.Network ? DeviceConnection.Network : DeviceConnection.Usb;
        lock (_lock)
        {
            if (kind == AttachEvent.Added)
            {
                _attached[e.Udid] = connection;
            }
            else if (kind == AttachEvent.Removed)
            {
                _attached.Remove(e.Udid);
            }

            _missingOnce.Remove(e.Udid);
        }

        EventReceived?.Invoke(new DeviceEvent(kind, e.Udid, connection));
    }

    private async Task ReconcileLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(ReconcileInterval, cancellationToken).ConfigureAwait(false);
                IReadOnlyList<AttachedDevice> listed;
                try
                {
                    listed = NativeDevice.List();
                }
                catch (IDeviceException)
                {
                    continue; // usbmuxd not reachable right now; the driver check reports that.
                }

                foreach (var e in Reconcile(listed))
                {
                    EventReceived?.Invoke(e);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Events that bring the known set in line with usbmuxd's list.</summary>
    internal List<DeviceEvent> Reconcile(IReadOnlyList<AttachedDevice> listed)
    {
        var events = new List<DeviceEvent>();
        var present = new Dictionary<string, DeviceConnection>(StringComparer.Ordinal);
        foreach (var device in listed)
        {
            // Prefer USB when usbmuxd lists the same device twice (USB + network).
            var connection = device.Connection == ConnectionType.Network ? DeviceConnection.Network : DeviceConnection.Usb;
            if (!present.TryGetValue(device.Udid, out var known) || known == DeviceConnection.Network)
            {
                present[device.Udid] = connection;
            }
        }

        lock (_lock)
        {
            foreach (var (udid, connection) in present)
            {
                _missingOnce.Remove(udid);
                if (connection == DeviceConnection.Usb && !_attached.ContainsKey(udid))
                {
                    _attached[udid] = connection;
                    events.Add(new DeviceEvent(AttachEvent.Added, udid, connection));
                }
            }

            foreach (var udid in _attached.Keys.Where(u => !present.ContainsKey(u)).ToList())
            {
                // Once could be a race with an attach in progress; twice in a row is gone.
                if (_missingOnce.Add(udid))
                {
                    continue;
                }

                _missingOnce.Remove(udid);
                events.Add(new DeviceEvent(AttachEvent.Removed, udid, _attached[udid]));
                _attached.Remove(udid);
            }
        }

        return events;
    }
}
