using IDeviceStudio.Native;

namespace IDeviceStudio.Devices.Management;

/// <summary>libirecovery events via <see cref="RecoveryEventWatcher"/>.</summary>
internal sealed class RecoveryEventSource : IRecoveryEventSource
{
    private readonly RecoveryEventWatcher _watcher = RecoveryEventWatcher.Create();

    public RecoveryEventSource()
    {
        _watcher.DeviceChanged += (_, e) => EventReceived?.Invoke(new RecoveryEvent(e.Added, e.Device));
    }

    public event Action<RecoveryEvent>? EventReceived;

    public event EventHandler<Exception>? HandlerFailed
    {
        add => _watcher.HandlerFailed += value;
        remove => _watcher.HandlerFailed -= value;
    }

    public void Start() => _watcher.Start();

    public void Dispose() => _watcher.Dispose();
}
