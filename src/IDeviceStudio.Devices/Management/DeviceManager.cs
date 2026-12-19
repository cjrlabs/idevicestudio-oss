using System.Collections.Immutable;
using System.Threading.Channels;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IDeviceStudio.Devices.Management;

/// <summary>
/// Tracks attached devices. All state changes happen on one processing loop fed by a channel:
/// native usbmuxd and libirecovery events, probe results and debounce timers are all posted there,
/// so there is no locking and no ordering race between plug, unplug and slow lockdown queries.
/// </summary>
/// <remarks>
/// A device in Recovery/DFU is a separate entry, keyed by <see cref="DeviceSnapshot.RecoveryKey"/>:
/// the same phone entering Recovery shows up as "normal entry removed, Recovery entry added".
/// </remarks>
public sealed partial class DeviceManager : IDeviceManager
{
    /// <summary>
    /// A "Removed" only counts after this delay. Cables wobble and devices re-enumerate
    /// (seen in the interop spike: Removed + Added within the same second).
    /// </summary>
    public static readonly TimeSpan RemoveDebounce = TimeSpan.FromSeconds(1.5);

    /// <summary>How often the pairing request is repeated while the trust dialog is open.</summary>
    public static readonly TimeSpan PairPollInterval = TimeSpan.FromSeconds(1);

    /// <summary>Give up waiting for "Trust" after this long.</summary>
    public static readonly TimeSpan PairTimeout = TimeSpan.FromMinutes(2);

    private readonly IDeviceEventSource _source;
    private readonly IRecoveryEventSource? _recoverySource;
    private readonly IDeviceProbe _probe;
    private readonly IDevicePairer _pairer;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Channel<Message> _messages = Channel.CreateUnbounded<Message>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<string, Task<PairingOutcome>> _pairing = new(StringComparer.Ordinal);

    // Loop-owned state (only touched on the processing loop).
    private readonly Dictionary<string, Tracked> _tracked = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];

    private ImmutableArray<DeviceSnapshot> _devices = [];
    private Task? _loop;
    private int _started;
    private int _disposed;

    public DeviceManager(ILogger<DeviceManager>? logger = null)
        : this(new UsbmuxEventSource(), new LockdownProbe(TimeProvider.System), new LockdownPairer(), TimeProvider.System, logger, new RecoveryEventSource())
    {
    }

    internal DeviceManager(IDeviceEventSource source, IDeviceProbe probe, IDevicePairer pairer, TimeProvider time, ILogger? logger = null, IRecoveryEventSource? recoverySource = null)
    {
        _source = source;
        _recoverySource = recoverySource;
        _probe = probe;
        _pairer = pairer;
        _time = time;
        _logger = logger ?? NullLogger.Instance;
        _source.EventReceived += e => _messages.Writer.TryWrite(new NativeEvent(e));
        if (_recoverySource is not null)
        {
            _recoverySource.EventReceived += e => _messages.Writer.TryWrite(new RecoveryNativeEvent(e));
        }
    }

    public IReadOnlyList<DeviceSnapshot> Devices => _devices;

    public event EventHandler<DeviceChangedEventArgs>? DeviceChanged;

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        _loop = Task.Run(ProcessAsync);
        _source.Start();
        try
        {
            _recoverySource?.Start();
        }
        catch (RecoveryException ex)
        {
            // Normal mode keeps working; only Recovery/DFU devices stay invisible.
            LogRecoveryUnavailable(ex);
        }
    }

    public void Refresh(string udid)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        _messages.Writer.TryWrite(new RefreshRequested(udid));
    }

    /// <summary>
    /// Repeats lockdownd_pair until the user answers the trust dialog, the timeout hits or the call
    /// is cancelled. A second call for the same device while one runs joins the running attempt.
    /// </summary>
    public Task<PairingOutcome> PairAsync(string udid, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        if (Volatile.Read(ref _disposed) == 1)
        {
            return Task.FromResult(PairingOutcome.Cancelled);
        }

        lock (_pairing)
        {
            if (_pairing.TryGetValue(udid, out var running))
            {
                return running;
            }

            var task = RunPairingAsync(udid, cancellationToken);
            _pairing[udid] = task;
            _ = task.ContinueWith(
                _ =>
                {
                    lock (_pairing)
                    {
                        _pairing.Remove(udid);
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return task;
        }
    }

    private async Task<PairingOutcome> RunPairingAsync(string udid, CancellationToken cancellationToken)
    {
        // Leave the caller's lock before any native work.
        await Task.Yield();
        CancellationTokenSource linked;
        try
        {
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        }
        catch (ObjectDisposedException)
        {
            return PairingOutcome.Cancelled;
        }

        using (linked)
        {
            var deadline = _time.GetUtcNow() + PairTimeout;
            LogPairingStarted(new RedactedUdid(udid));
            try
            {
                while (true)
                {
                    var step = await _pairer.TryPairAsync(udid, linked.Token).ConfigureAwait(false);
                    switch (step)
                    {
                        case PairStep.Paired:
                            return Finish(PairingOutcome.Paired, probe: true);
                        case PairStep.Denied:
                            _messages.Writer.TryWrite(new PairingProgress(udid, DeviceState.PairingDenied));
                            return Finish(PairingOutcome.Denied, probe: false);
                        case PairStep.Failed:
                            return Finish(PairingOutcome.Failed, probe: true);
                        case PairStep.Locked:
                            _messages.Writer.TryWrite(new PairingProgress(udid, DeviceState.Locked));
                            break;
                        default:
                            _messages.Writer.TryWrite(new PairingProgress(udid, DeviceState.WaitingForTrust));
                            break;
                    }

                    if (_time.GetUtcNow() >= deadline)
                    {
                        return Finish(PairingOutcome.TimedOut, probe: true);
                    }

                    await Task.Delay(PairPollInterval, _time, linked.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                return Finish(PairingOutcome.Cancelled, probe: true);
            }
        }

        // Afterwards re-read the real state (Ready after success, NotPaired after a timeout ...).
        PairingOutcome Finish(PairingOutcome outcome, bool probe)
        {
            if (probe)
            {
                _messages.Writer.TryWrite(new RefreshRequested(udid));
            }

            LogPairingFinished(new RedactedUdid(udid), outcome);
            return outcome;
        }
    }

    /// <summary>Idempotent: the host stops it and the DI container disposes it again.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        // Unsubscribe first: no native callbacks after this (the source drops the synthetic removals).
        _source.Dispose();
        _recoverySource?.Dispose();
        _messages.Writer.TryComplete();
        await _shutdown.CancelAsync().ConfigureAwait(false);
        if (_loop is not null)
        {
            await _loop.ConfigureAwait(false);
        }

        _shutdown.Dispose();
    }

    private async Task ProcessAsync()
    {
        await foreach (var message in _messages.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                Handle(message);
            }
#pragma warning disable CA1031 // The loop must survive any single failure (incl. faulty DeviceChanged handlers).
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogLoopError(ex);
            }
        }

        foreach (var tracked in _tracked.Values)
        {
            tracked.Cancel();
        }
    }

    private void Handle(Message message)
    {
        switch (message)
        {
            case NativeEvent { Event: var e }:
                // MVP: USB only. Wi-Fi sync devices report a second connection with the same UDID.
                if (e.Connection != DeviceConnection.Usb)
                {
                    return;
                }

                switch (e.Kind)
                {
                    case AttachEvent.Added: OnAdded(e.Udid); break;
                    case AttachEvent.Removed: OnRemoved(e.Udid); break;
                    case AttachEvent.Paired: StartProbe(e.Udid); break;
                }

                break;

            case RecoveryNativeEvent { Event: var e }:
                if (e.Added)
                {
                    OnRecoveryAdded(e.Device);
                }
                else
                {
                    OnRemoved(DeviceSnapshot.RecoveryKey(e.Device.Ecid));
                }

                break;

            case RefreshRequested r:
                StartProbe(r.Udid);
                break;

            case PairingProgress p:
                // The pairing loop knows better than a probe still running: stop it, show the step.
                if (_tracked.TryGetValue(p.Udid, out var pairing) && pairing.PendingRemoval is null && pairing.Snapshot.State != p.State)
                {
                    pairing.Cancel();
                    pairing.Snapshot = pairing.Snapshot with { State = p.State, Error = null };
                    Publish(DeviceChangeKind.Updated, pairing.Snapshot);
                }

                break;

            case RemoveConfirmed r:
                if (_tracked.TryGetValue(r.Udid, out var removed) && removed.PendingRemoval == r.Token)
                {
                    removed.Cancel();
                    _tracked.Remove(r.Udid);
                    _order.Remove(r.Udid);
                    Publish(DeviceChangeKind.Removed, removed.Snapshot);
                    LogRemoved(new RedactedUdid(r.Udid));
                }

                break;

            case ProbeCompleted p:
                if (_tracked.TryGetValue(p.Udid, out var probed) && probed.ProbeGeneration == p.Generation)
                {
                    probed.Snapshot = Apply(probed.Snapshot, p.Result);
                    Publish(DeviceChangeKind.Updated, probed.Snapshot);
                    LogProbed(new RedactedUdid(p.Udid), probed.Snapshot.State, probed.Snapshot.ProductType, probed.Snapshot.ProductVersion);
                }

                break;
        }
    }

    private void OnAdded(string udid)
    {
        if (_tracked.TryGetValue(udid, out var existing))
        {
            // Came back within the debounce window (or a duplicate Added): keep it, query again.
            existing.PendingRemoval = null;
            StartProbe(udid);
            return;
        }

        var tracked = new Tracked(new DeviceSnapshot { Udid = udid, Connection = DeviceConnection.Usb, State = DeviceState.Connecting });
        _tracked.Add(udid, tracked);
        _order.Add(udid);
        Publish(DeviceChangeKind.Added, tracked.Snapshot);
        LogAdded(new RedactedUdid(udid));
        StartProbe(udid);
    }

    private void OnRecoveryAdded(RecoveryDeviceInfo device)
    {
        var key = DeviceSnapshot.RecoveryKey(device.Ecid);
        var snapshot = new DeviceSnapshot
        {
            Udid = key,
            Connection = DeviceConnection.Usb,
            State = device.Mode == RecoveryMode.Recovery ? DeviceState.Recovery : DeviceState.Dfu,
            ProductType = device.ProductType,
            HardwareModel = device.HardwareModel,
            Recovery = new RecoveryDetails
            {
                Ecid = device.Ecid,
                ChipId = device.ChipId,
                BoardId = device.BoardId,
                IsKis = device.Mode == RecoveryMode.DfuKis,
                BootromVersion = device.BootromVersion,
            },
        };

        if (_tracked.TryGetValue(key, out var existing))
        {
            // Back within the debounce window (USB re-enumeration, or Recovery ↔ DFU).
            existing.PendingRemoval = null;
            existing.Snapshot = snapshot;
            Publish(DeviceChangeKind.Updated, existing.Snapshot);
            return;
        }

        _tracked.Add(key, new Tracked(snapshot));
        _order.Add(key);
        Publish(DeviceChangeKind.Added, snapshot);
        LogRecoveryAdded(new RedactedUdid(key), snapshot.State, snapshot.ProductType);
    }

    private void OnRemoved(string udid)
    {
        if (!_tracked.TryGetValue(udid, out var tracked))
        {
            return;
        }

        // A probe against a vanished device only produces errors; stop it and decide after the debounce.
        tracked.Cancel();
        var token = new object();
        tracked.PendingRemoval = token;
        _ = ConfirmRemovalLaterAsync(udid, token);
    }

    private async Task ConfirmRemovalLaterAsync(string udid, object token)
    {
        try
        {
            await Task.Delay(RemoveDebounce, _time, _shutdown.Token).ConfigureAwait(false);
            _messages.Writer.TryWrite(new RemoveConfirmed(udid, token));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void StartProbe(string udid)
    {
        // Recovery/DFU entries have no lockdown to ask; libirecovery events keep them current.
        if (!_tracked.TryGetValue(udid, out var tracked) || tracked.PendingRemoval is not null || tracked.Snapshot.IsInRecoveryOrDfu)
        {
            return;
        }

        tracked.Cancel();
        var generation = ++tracked.ProbeGeneration;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        tracked.ProbeCancellation = cts;
        _ = RunProbeAsync(udid, generation, cts);
    }

    /// <summary>Owns <paramref name="cts"/> and disposes it; the loop only ever cancels it.</summary>
    private async Task RunProbeAsync(string udid, int generation, CancellationTokenSource cts)
    {
        ProbeResult result;
        try
        {
            result = await _probe.ProbeAsync(udid, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            cts.Dispose();
            return;
        }
#pragma warning disable CA1031 // Any probe failure becomes an Error state, never an unobserved task exception.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            result = new ProbeResult(DeviceState.Error, Error: ex.Message);
        }

        cts.Dispose();
        _messages.Writer.TryWrite(new ProbeCompleted(udid, generation, result));
    }

    private static DeviceSnapshot Apply(DeviceSnapshot current, ProbeResult result) => current with
    {
        State = result.State,
        // Keep previously known values if a later probe could not read them (e.g. error state).
        ProductType = result.ProductType ?? current.ProductType,
        ProductVersion = result.ProductVersion ?? current.ProductVersion,
        BuildVersion = result.BuildVersion ?? current.BuildVersion,
        DeviceName = result.DeviceName ?? current.DeviceName,
        DeviceClass = result.DeviceClass ?? current.DeviceClass,
        HardwareModel = result.HardwareModel ?? current.HardwareModel,
        Error = result.Error,
    };

    private void Publish(DeviceChangeKind kind, DeviceSnapshot snapshot)
    {
        _devices = [.. _order.Select(u => _tracked[u].Snapshot)];
        DeviceChanged?.Invoke(this, new DeviceChangedEventArgs(kind, snapshot));
    }

    /// <summary>UDIDs identify a device permanently: log only the last characters.</summary>
    internal static string Redact(string udid) => udid.Length <= 6 ? "…" : "…" + udid[^6..];

    /// <summary>Redacts lazily, only when a log entry is actually written.</summary>
    private readonly record struct RedactedUdid(string Value)
    {
        public override string ToString() => Redact(Value);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Udid} attached")]
    private partial void LogAdded(RedactedUdid udid);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Udid} removed")]
    private partial void LogRemoved(RedactedUdid udid);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Udid}: {State}, {ProductType}, iOS {ProductVersion}")]
    private partial void LogProbed(RedactedUdid udid, DeviceState state, string? productType, string? productVersion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Udid}: pairing requested")]
    private partial void LogPairingStarted(RedactedUdid udid);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Udid}: pairing {Outcome}")]
    private partial void LogPairingFinished(RedactedUdid udid, PairingOutcome outcome);

    [LoggerMessage(Level = LogLevel.Information, Message = "Device {Key} attached in {State}, {ProductType}")]
    private partial void LogRecoveryAdded(RedactedUdid key, DeviceState state, string? productType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Recovery/DFU detection unavailable")]
    private partial void LogRecoveryUnavailable(Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Device manager loop error")]
    private partial void LogLoopError(Exception ex);

    private sealed class Tracked(DeviceSnapshot snapshot)
    {
        public DeviceSnapshot Snapshot { get; set; } = snapshot;

        public int ProbeGeneration { get; set; }

        public CancellationTokenSource? ProbeCancellation { get; set; }

        /// <summary>Non-null while a Removed is being debounced; identifies that removal.</summary>
        public object? PendingRemoval { get; set; }

        public void Cancel()
        {
            ProbeGeneration++; // invalidates results of running probes
            try
            {
                ProbeCancellation?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The probe already finished and disposed its token source.
            }

            ProbeCancellation = null;
        }
    }

    private abstract record Message;

    private sealed record NativeEvent(DeviceEvent Event) : Message;

    private sealed record RecoveryNativeEvent(RecoveryEvent Event) : Message;

    private sealed record RefreshRequested(string Udid) : Message;

    private sealed record RemoveConfirmed(string Udid, object Token) : Message;

    private sealed record PairingProgress(string Udid, DeviceState State) : Message;

    private sealed record ProbeCompleted(string Udid, int Generation, ProbeResult Result) : Message;
}
