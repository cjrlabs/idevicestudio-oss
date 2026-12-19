using System.Runtime.InteropServices;
using IDeviceStudio.Native.Interop;

namespace IDeviceStudio.Native;

/// <summary>idevice_error_t.</summary>
public enum IDeviceError
{
    Success = 0,
    InvalidArg = -1,
    UnknownError = -2,
    NoDevice = -3,
    NotEnoughData = -4,
    ConnectionRefused = -5,
    SslError = -6,
    Timeout = -7,
}

/// <summary>lockdownd_error_t.</summary>
public enum LockdownError
{
    Success = 0,
    InvalidArg = -1,
    InvalidConf = -2,
    PlistError = -3,
    PairingFailed = -4,
    SslError = -5,
    DictError = -6,
    ReceiveTimeout = -7,
    MuxError = -8,
    NoRunningSession = -9,
    InvalidResponse = -10,
    MissingKey = -11,
    MissingValue = -12,
    GetProhibited = -13,
    SetProhibited = -14,
    RemoveProhibited = -15,
    ImmutableValue = -16,
    PasswordProtected = -17,
    UserDeniedPairing = -18,
    PairingDialogResponsePending = -19,
    MissingHostId = -20,
    InvalidHostId = -21,
    SessionActive = -22,
    SessionInactive = -23,
    MissingSessionId = -24,
    InvalidSessionId = -25,
    MissingService = -26,
    InvalidService = -27,
    ServiceLimit = -28,
    MissingPairRecord = -29,
    SavePairRecordFailed = -30,
    InvalidPairRecord = -31,
    InvalidActivationRecord = -32,
    MissingActivationRecord = -33,
    ServiceProhibited = -34,
    EscrowLocked = -35,
    PairingProhibitedOverThisConnection = -36,
    FmipProtected = -37,
    McProtected = -38,
    McChallengeRequired = -39,
    UnknownError = -256,
}

public static class LockdownErrorExtensions
{
    /// <summary>
    /// True when the error means "not trusted (yet)": the app should show the pairing assistant
    /// instead of a generic error.
    /// </summary>
    public static bool IsPairingProblem(this LockdownError error) => error is
        LockdownError.PasswordProtected or
        LockdownError.UserDeniedPairing or
        LockdownError.PairingDialogResponsePending or
        LockdownError.MissingHostId or
        LockdownError.InvalidHostId or
        LockdownError.MissingPairRecord or
        LockdownError.InvalidPairRecord or
        LockdownError.PairingFailed;
}

/// <summary>A libimobiledevice call failed with an idevice_error_t.</summary>
public sealed class IDeviceException : Exception
{
    public IDeviceException(IDeviceError error, string operation)
        : base($"{operation} failed: {Describe(error)} ({(int)error})")
    {
        Error = error;
    }

    public IDeviceError Error { get; }

    private static string Describe(IDeviceError error)
        => Marshal.PtrToStringUTF8(LibIMobileDevice.idevice_strerror(error)) ?? error.ToString();
}

/// <summary>A lockdownd call failed with a lockdownd_error_t.</summary>
public sealed class LockdownException : Exception
{
    public LockdownException(LockdownError error, string operation)
        : base($"{operation} failed: {Describe(error)} ({(int)error})")
    {
        Error = error;
    }

    public LockdownError Error { get; }

    private static string Describe(LockdownError error)
        => Marshal.PtrToStringUTF8(LibIMobileDevice.lockdownd_strerror(error)) ?? error.ToString();
}

/// <summary>diagnostics_relay_error_t (diagnostics_relay.h).</summary>
public enum DiagnosticsRelayError
{
    Success = 0,
    InvalidArg = -1,
    PlistError = -2,
    MuxError = -3,
    UnknownRequest = -4,
    UnknownError = -256,
}

/// <summary>diagnostics_relay_action_t flags.</summary>
[Flags]
public enum DiagnosticsRelayAction
{
    None = 0,

    /// <summary>Act only after the client disconnects (lets the call return cleanly).</summary>
    WaitForDisconnect = 1 << 1,
    DisplayPass = 1 << 2,
    DisplayFail = 1 << 3,
}

/// <summary>A diagnostics_relay call failed.</summary>
public sealed class DiagnosticsRelayException : Exception
{
    public DiagnosticsRelayException(DiagnosticsRelayError error, string operation)
        : base($"{operation} failed: {error} ({(int)error})")
    {
        Error = error;
    }

    public DiagnosticsRelayError Error { get; }
}

/// <summary>service_error_t (service.h).</summary>
public enum ServiceError
{
    Success = 0,
    InvalidArg = -1,
    MuxError = -3,
    SslError = -4,
    StartServiceError = -5,
    NotEnoughData = -6,
    Timeout = -7,
    UnknownError = -256,
}

/// <summary>A generic service connection failed.</summary>
public sealed class ServiceException : Exception
{
    public ServiceException(ServiceError error, string operation)
        : base($"{operation} failed: {error} ({(int)error})")
    {
        Error = error;
    }

    public ServiceError Error { get; }
}

/// <summary>afc_error_t (afc.h).</summary>
public enum AfcError
{
    Success = 0,
    UnknownError = 1,
    OpHeaderInvalid = 2,
    NoResources = 3,
    ReadError = 4,
    WriteError = 5,
    UnknownPacketType = 6,
    InvalidArg = 7,
    ObjectNotFound = 8,
    ObjectIsDir = 9,
    PermDenied = 10,
    ServiceNotConnected = 11,
    OpTimeout = 12,
    TooMuchData = 13,
    EndOfData = 14,
    OpNotSupported = 15,
    ObjectExists = 16,
    ObjectBusy = 17,
    NoSpaceLeft = 18,
    OpWouldBlock = 19,
    IoError = 20,
    OpInterrupted = 21,
    OpInProgress = 22,
    InternalError = 23,
    MuxError = 30,
    NoMem = 31,
    NotEnoughData = 32,
    DirNotEmpty = 33,
    SslError = 34,
}

/// <summary>An AFC call failed.</summary>
public sealed class AfcException : Exception
{
    public AfcException(AfcError error, string operation)
        : base($"{operation} failed: {Describe(error)} ({(int)error})")
    {
        Error = error;
    }

    public AfcError Error { get; }

    private static string Describe(AfcError error)
        => Marshal.PtrToStringUTF8(LibIMobileDevice.afc_strerror(error)) ?? error.ToString();
}

/// <summary>syslog_relay_error_t (syslog_relay.h).</summary>
public enum SyslogRelayError
{
    Success = 0,
    InvalidArg = -1,
    MuxError = -2,
    SslError = -3,
    NotEnoughData = -4,
    Timeout = -5,
    UnknownError = -256,
}

/// <summary>A syslog_relay call failed (MuxError: the device went away).</summary>
public sealed class SyslogRelayException : Exception
{
    public SyslogRelayException(SyslogRelayError error, string operation)
        : base($"{operation} failed: {error} ({(int)error})")
    {
        Error = error;
    }

    public SyslogRelayError Error { get; }
}

/// <summary>irecv_error_t (libirecovery.h).</summary>
public enum RecoveryError
{
    Success = 0,
    NoDevice = -1,
    OutOfMemory = -2,
    UnableToConnect = -3,
    InvalidInput = -4,
    FileNotFound = -5,
    UsbUpload = -6,
    UsbStatus = -7,
    UsbInterface = -8,
    UsbConfiguration = -9,
    Pipe = -10,
    Timeout = -11,
    Unsupported = -254,
    UnknownError = -255,
}

/// <summary>A libirecovery call failed.</summary>
public sealed class RecoveryException : Exception
{
    public RecoveryException(RecoveryError error, string operation)
        : base($"{operation} failed: {Describe(error)} ({(int)error})")
    {
        Error = error;
    }

    public RecoveryError Error { get; }

    private static string Describe(RecoveryError error)
        => Marshal.PtrToStringUTF8(LibIRecovery.irecv_strerror(error)) ?? error.ToString();
}

/// <summary>
/// instproxy_error_t (installation_proxy.h). Values below -6 map the device's error names
/// (e.g. ApplicationVerificationFailed); only the common ones are named here.
/// </summary>
public enum InstProxyError
{
    Success = 0,
    InvalidArg = -1,
    PlistError = -2,
    ConnFailed = -3,
    OpInProgress = -4,
    OpFailed = -5,
    ReceiveTimeout = -6,
    UnknownError = -256,
}

/// <summary>An installation_proxy call failed.</summary>
public sealed class InstProxyException : Exception
{
    public InstProxyException(InstProxyError error, string operation, string? deviceError = null, string? deviceDescription = null)
        : base($"{operation} failed: {error} ({(int)error})")
    {
        Error = error;
        DeviceError = deviceError;
        DeviceDescription = deviceDescription;
    }

    public InstProxyError Error { get; }

    /// <summary>The device's error name, e.g. ApplicationVerificationFailed.</summary>
    public string? DeviceError { get; }

    /// <summary>The device's explanation (English).</summary>
    public string? DeviceDescription { get; }
}

/// <summary>sbservices_error_t (sbservices.h).</summary>
public enum SbServicesError
{
    Success = 0,
    InvalidArg = -1,
    PlistError = -2,
    ConnFailed = -3,
    UnknownError = -256,
}

/// <summary>A springboardservices call failed.</summary>
public sealed class SbServicesException : Exception
{
    public SbServicesException(SbServicesError error, string operation)
        : base($"{operation} failed: {error} ({(int)error})")
    {
        Error = error;
    }

    public SbServicesError Error { get; }
}

/// <summary>house_arrest_error_t (house_arrest.h).</summary>
public enum HouseArrestError
{
    Success = 0,
    InvalidArg = -1,
    PlistError = -2,
    ConnFailed = -3,
    InvalidMode = -4,
    UnknownError = -256,
}

/// <summary>A house_arrest call failed, or the device refused the app (e.g. no file sharing).</summary>
public sealed class HouseArrestException : Exception
{
    public HouseArrestException(HouseArrestError error, string operation, string? deviceError = null)
        : base($"{operation} failed: {error} ({(int)error}){(deviceError is null ? string.Empty : ": " + deviceError)}")
    {
        Error = error;
        DeviceError = deviceError;
    }

    public HouseArrestError Error { get; }

    /// <summary>The device's answer, e.g. InstallationLookupFailed.</summary>
    public string? DeviceError { get; }
}

/// <summary>property_list_service_error_t (property_list_service.h).</summary>
public enum PropertyListServiceError
{
    Success = 0,
    InvalidArg = -1,
    PlistError = -2,
    MuxError = -3,
    SslError = -4,
    ReceiveTimeout = -5,
    NotEnoughData = -6,
    UnknownError = -256,
}

/// <summary>A MCInstall request failed: transport error or the device's answer (Status "Error", ErrorChain).</summary>
public sealed class McInstallException : Exception
{
    public McInstallException(string message, PropertyListServiceError transport = PropertyListServiceError.Success, string? deviceError = null)
        : base(deviceError is null ? $"{message} ({transport})" : $"{message}: {deviceError}")
    {
        Transport = transport;
        DeviceError = deviceError;
    }

    public PropertyListServiceError Transport { get; }

    /// <summary>The device's description (first entry of ErrorChain), e.g. "The profile … is not installed".</summary>
    public string? DeviceError { get; }
}
