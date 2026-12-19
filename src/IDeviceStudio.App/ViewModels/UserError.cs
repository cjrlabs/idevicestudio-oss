using IDeviceStudio.App.Resources;
using IDeviceStudio.Devices;

namespace IDeviceStudio.App.ViewModels;

/// <summary>
/// An error as the user sees it everywhere in the app: what happened (the operation's own sentence),
/// what to do (from the cause, when we know it) and the technical text under "Show details".
/// Rendered by the shared template in App.axaml.
/// </summary>
public sealed record UserError(string Message, string? Hint, string? Details)
{
    public bool HasHint => !string.IsNullOrEmpty(Hint);

    public bool HasDetails => !string.IsNullOrEmpty(Details);

    /// <param name="message">What failed, in the words of the operation ("The crash reports couldn't be loaded.").</param>
    /// <param name="error">The exception; its cause adds a "what to do" line.</param>
    public static UserError From(string message, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new UserError(message, HintFor(ErrorClassifier.Classify(error)), ErrorClassifier.Describe(error));
    }

    /// <summary>A known outcome without an exception (cancelled, another install running …).</summary>
    public static UserError Plain(string message) => new(message, null, null);

    internal static string? HintFor(ErrorCause cause) => cause switch
    {
        ErrorCause.DeviceLocked => Strings.ErrorHintDeviceLocked,
        ErrorCause.NotTrusted => Strings.ErrorHintNotTrusted,
        ErrorCause.DeviceDisconnected => Strings.ErrorHintDeviceDisconnected,
        ErrorCause.DeviceCommunication => Strings.ErrorHintDeviceCommunication,
        ErrorCause.Network => Strings.ErrorHintNetwork,
        ErrorCause.Certificate => Strings.ErrorHintCertificate,
        ErrorCause.DiskFull => Strings.ErrorHintDiskFull,
        ErrorCause.NoAccess => Strings.ErrorHintNoAccess,
        ErrorCause.FileInUse => Strings.ErrorHintFileInUse,
        _ => null,
    };
}
