namespace IDeviceStudio.Core.Maintenance;

/// <summary>
/// Erase all content and settings (no flash: the device keeps its iOS and restarts into setup). Destructive: the UI
/// asks for explicit confirmation and shows the Find My state first. Activation Lock stays as it is.
/// </summary>
public interface IEraseService
{
    /// <summary>
    /// Returns once the device accepted the request and was told to restart (the wipe runs on the next start).
    /// False: the restart couldn't be triggered; the user has to restart the device.
    /// </summary>
    Task<bool> EraseAsync(string udid, CancellationToken cancellationToken = default);
}
