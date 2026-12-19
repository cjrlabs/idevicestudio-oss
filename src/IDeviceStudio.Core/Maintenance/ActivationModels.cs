namespace IDeviceStudio.Core.Maintenance;

public enum ActivationOutcome
{
    Activated,

    /// <summary>Apple's server asks for input (Activation Lock: Apple Account, or a passcode). Set up on the device.</summary>
    NeedsInput,

    Failed,
}

/// <param name="Outcome">What happened.</param>
/// <param name="Detail">Failed step or Apple's message, for the log (no device identifiers).</param>
public sealed record ActivationResult(ActivationOutcome Outcome, string? Detail);

/// <summary>
/// Activates a device with Apple's activation server, as the setup assistant would. Activation Lock is never bypassed:
/// a locked device answers <see cref="ActivationOutcome.NeedsInput"/>.
/// </summary>
public interface IActivationService
{
    Task<ActivationResult> ActivateAsync(string udid, CancellationToken cancellationToken = default);
}
