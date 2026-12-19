using System.Globalization;
using System.Security.Authentication;
using IDeviceStudio.Native;

namespace IDeviceStudio.Devices;

/// <summary>Causes the user can do something about. Everything else is <see cref="Unknown"/>.</summary>
public enum ErrorCause
{
    Unknown,

    /// <summary>The device is locked with a passcode: unlock it.</summary>
    DeviceLocked,

    /// <summary>"Trust this computer" missing or declined.</summary>
    NotTrusted,

    /// <summary>The device went away (unplugged, restarting).</summary>
    DeviceDisconnected,

    /// <summary>The device answered with an error or not at all: reconnect, restart.</summary>
    DeviceCommunication,

    /// <summary>No internet or the server didn't answer.</summary>
    Network,

    /// <summary>TLS certificate rejected; usually a wrong clock.</summary>
    Certificate,

    DiskFull,

    /// <summary>No permission for the chosen file or folder.</summary>
    NoAccess,

    /// <summary>Another program has the file open.</summary>
    FileInUse,
}

/// <summary>
/// Maps an exception (and its inner exceptions) to a cause the UI can explain in plain words, and
/// to a compact technical text for "Show details" and support.
/// </summary>
public static class ErrorClassifier
{
    private const int HResultDiskFull = unchecked((int)0x80070070);
    private const int HResultHandleDiskFull = unchecked((int)0x80070027);
    private const int HResultSharingViolation = unchecked((int)0x80070020);
    private const int HResultLockViolation = unchecked((int)0x80070021);

    public static ErrorCause Classify(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);

        // The most specific cause sits deepest: our services wrap native errors in friendlier ones.
        var cause = ErrorCause.Unknown;
        for (var current = error; current is not null; current = current.InnerException)
        {
            var found = ClassifyOne(current);
            if (found != ErrorCause.Unknown)
            {
                cause = found;
            }
        }

        return cause;
    }

    /// <summary>"Type: message" per exception in the chain, no stack trace.</summary>
    public static string Describe(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var lines = new List<string>();
        for (var current = error; current is not null; current = current.InnerException)
        {
            var line = $"{current.GetType().Name}: {current.Message}";
            line += current switch
            {
                HttpRequestException { HttpRequestError: var kind and not HttpRequestError.Unknown } => $" ({kind})",
                IOException or UnauthorizedAccessException => string.Create(CultureInfo.InvariantCulture, $" (0x{current.HResult:X8})"),
                _ => string.Empty,
            };
            lines.Add(line);
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static ErrorCause ClassifyOne(Exception error) => error switch
    {
        LockdownException { Error: LockdownError.PasswordProtected } => ErrorCause.DeviceLocked,
        LockdownException { Error: var e } when e.IsPairingProblem() => ErrorCause.NotTrusted,
        LockdownException { Error: LockdownError.MuxError } => ErrorCause.DeviceDisconnected,
        LockdownException => ErrorCause.DeviceCommunication,
        IDeviceException { Error: IDeviceError.NoDevice } => ErrorCause.DeviceDisconnected,
        IDeviceException or AfcException or ServiceException or SyslogRelayException or DiagnosticsRelayException => ErrorCause.DeviceCommunication,
        AuthenticationException => ErrorCause.Certificate,
        HttpRequestException or TaskCanceledException { InnerException: TimeoutException } => ErrorCause.Network,
        UnauthorizedAccessException => ErrorCause.NoAccess,
        IOException { HResult: HResultDiskFull or HResultHandleDiskFull } => ErrorCause.DiskFull,
        IOException { HResult: HResultSharingViolation or HResultLockViolation } => ErrorCause.FileInUse,
        _ => ErrorCause.Unknown,
    };
}
