namespace IDeviceStudio.Core.Firmware;

/// <summary>What the user sees during a restore.</summary>
public enum RestoreStage
{
    /// <summary>Checking the device, asking Apple for the signature.</summary>
    Preparing,

    /// <summary>The app put the device into Recovery and waits for it to show up there.</summary>
    EnteringRecovery,

    /// <summary>Boot files are sent, the device starts the restore environment.</summary>
    StartingRestore,

    /// <summary>The system image is copied to the device (the longest part).</summary>
    CopyingSystem,

    VerifyingSystem,

    /// <summary>Firmware for baseband, battery, Secure Enclave … (no fine progress).</summary>
    UpdatingFirmware,
}

/// <param name="Stage">Current stage.</param>
/// <param name="Fraction">0–1 within the stage, as idevicerestore reports it. Only copying and verifying report it
/// densely; the other stages send a few values minutes apart.</param>
public readonly record struct RestoreProgress(RestoreStage Stage, double Fraction);

/// <param name="Ecid">Device to restore (in Recovery or DFU).</param>
/// <param name="IpswPath">Verified IPSW.</param>
/// <param name="Erase">True: erase all data. False: update, user data is kept.</param>
public sealed record RestoreRequest(ulong Ecid, string IpswPath, bool Erase);

/// <param name="Succeeded">Exit code 0.</param>
/// <param name="ExitCode">idevicerestore's exit code.</param>
/// <param name="Error">The last error line (redacted), if any.</param>
public sealed record RestoreResult(bool Succeeded, int ExitCode, string? Error);

/// <summary>Runs idevicerestore as a child process for a device in Recovery or DFU.</summary>
public interface IRestoreRunner
{
    /// <param name="request">What to restore.</param>
    /// <param name="progress">Stage and overall percent.</param>
    /// <param name="output">Every output line, already redacted (ECID, serial, nonces), for "Show details".</param>
    /// <param name="cancellationToken">Kills the process. Only for app shutdown: a restore stopped midway leaves the device in Recovery.</param>
    Task<RestoreResult> RunAsync(RestoreRequest request, IProgress<RestoreProgress>? progress, Action<string>? output, CancellationToken cancellationToken = default);
}
