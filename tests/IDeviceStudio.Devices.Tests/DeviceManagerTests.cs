using System.Collections.Concurrent;
using System.Threading.Channels;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Native;
using Microsoft.Extensions.Time.Testing;

namespace IDeviceStudio.Devices.Tests;

public sealed class DeviceManagerTests : IAsyncDisposable
{
    private const string Udid = "00008020-001234567890ABCD";
    private const string OtherUdid = "00008030-00FEDCBA09876543";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly FakeEventSource _source = new();
    private readonly FakeRecoverySource _recovery = new();
    private readonly FakeProbe _probe = new();
    private readonly FakePairer _pairer = new();
    private readonly SignalingTimeProvider _time = new();
    private readonly DeviceManager _manager;
    private readonly Channel<DeviceChangedEventArgs> _events = Channel.CreateUnbounded<DeviceChangedEventArgs>();

    public DeviceManagerTests()
    {
        _manager = new DeviceManager(_source, _probe, _pairer, _time, recoverySource: _recovery);
        _manager.DeviceChanged += (_, e) => _events.Writer.TryWrite(e);
        _manager.Start();
    }

    public async ValueTask DisposeAsync() => await _manager.DisposeAsync();

    [Fact]
    public async Task Added_device_is_reported_connecting_then_probed()
    {
        _source.Raise(AttachEvent.Added, Udid);

        var added = await NextAsync();
        Assert.Equal(DeviceChangeKind.Added, added.Kind);
        Assert.Equal(DeviceState.Connecting, added.Device.State);

        var updated = await NextAsync();
        Assert.Equal(DeviceChangeKind.Updated, updated.Kind);
        Assert.Equal(DeviceState.Ready, updated.Device.State);
        Assert.Equal("iPhone10,1", updated.Device.ProductType);
        Assert.Single(_manager.Devices);
    }

    [Fact]
    public async Task Network_connections_are_ignored()
    {
        _source.Raise(AttachEvent.Added, OtherUdid, DeviceConnection.Network);
        _source.Raise(AttachEvent.Added, Udid);

        var first = await NextAsync();
        Assert.Equal(Udid, first.Device.Udid);
        await NextAsync(); // probe of Udid
        Assert.All(_manager.Devices, d => Assert.Equal(Udid, d.Udid));
    }

    [Fact]
    public async Task Removed_only_after_debounce()
    {
        await AttachReadyAsync(Udid);

        _source.Raise(AttachEvent.Removed, Udid);
        await _time.WaitForTimerAsync(Timeout);

        _time.Advance(DeviceManager.RemoveDebounce - TimeSpan.FromMilliseconds(100));
        await AssertNoEventAsync();
        Assert.Single(_manager.Devices);

        _time.Advance(TimeSpan.FromMilliseconds(200));
        var removed = await NextAsync();
        Assert.Equal(DeviceChangeKind.Removed, removed.Kind);
        Assert.Empty(_manager.Devices);
    }

    [Fact]
    public async Task Reattach_within_debounce_keeps_device_and_probes_again()
    {
        await AttachReadyAsync(Udid);
        var probesBefore = _probe.Calls;

        _source.Raise(AttachEvent.Removed, Udid);
        await _time.WaitForTimerAsync(Timeout);
        _source.Raise(AttachEvent.Added, Udid);

        var updated = await NextAsync();
        Assert.Equal(DeviceChangeKind.Updated, updated.Kind);
        Assert.Equal(probesBefore + 1, _probe.Calls);

        _time.Advance(DeviceManager.RemoveDebounce * 2);
        await AssertNoEventAsync();
        Assert.Single(_manager.Devices);
    }

    [Fact]
    public async Task Result_of_a_probe_for_a_removed_device_is_dropped()
    {
        var slow = new TaskCompletionSource<ProbeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _probe.Handler = (_, _) => slow.Task;

        _source.Raise(AttachEvent.Added, Udid);
        Assert.Equal(DeviceChangeKind.Added, (await NextAsync()).Kind);

        _source.Raise(AttachEvent.Removed, Udid);
        await _time.WaitForTimerAsync(Timeout);
        _time.Advance(DeviceManager.RemoveDebounce);
        Assert.Equal(DeviceChangeKind.Removed, (await NextAsync()).Kind);

        slow.SetResult(new ProbeResult(DeviceState.Ready, ProductType: "iPhone10,1"));
        await AssertNoEventAsync();
        Assert.Empty(_manager.Devices);
    }

    [Fact]
    public async Task Paired_event_probes_again()
    {
        _probe.Handler = (_, _) => Task.FromResult(new ProbeResult(DeviceState.WaitingForTrust, ProductType: "iPad11,2"));
        _source.Raise(AttachEvent.Added, Udid);
        await NextAsync();
        Assert.Equal(DeviceState.WaitingForTrust, (await NextAsync()).Device.State);

        _probe.Handler = (_, _) => Task.FromResult(new ProbeResult(DeviceState.Ready, ProductType: "iPad11,2", DeviceName: "iPad"));
        _source.Raise(AttachEvent.Paired, Udid);

        var updated = await NextAsync();
        Assert.Equal(DeviceState.Ready, updated.Device.State);
        Assert.Equal("iPad", updated.Device.DeviceName);
    }

    [Fact]
    public async Task Probe_exception_becomes_error_state_and_keeps_known_values()
    {
        await AttachReadyAsync(Udid);

        _probe.Handler = (_, _) => throw new InvalidOperationException("boom");
        _manager.Refresh(Udid);

        var updated = await NextAsync();
        Assert.Equal(DeviceState.Error, updated.Device.State);
        Assert.Equal("boom", updated.Device.Error);
        Assert.Equal("iPhone10,1", updated.Device.ProductType);
    }

    [Fact]
    public async Task Devices_keep_attach_order()
    {
        await AttachReadyAsync(Udid);
        await AttachReadyAsync(OtherUdid);

        Assert.Equal([Udid, OtherUdid], _manager.Devices.Select(d => d.Udid));
    }

    [Fact]
    public async Task Dispose_twice_is_safe()
    {
        await _manager.DisposeAsync();
        await _manager.DisposeAsync();
    }

    [Fact]
    public async Task Pairing_reports_dialog_then_succeeds_and_probes()
    {
        await AttachReadyAsync(Udid);
        _pairer.Steps.Enqueue(PairStep.DialogShown);
        _pairer.Steps.Enqueue(PairStep.Paired);

        var pairing = _manager.PairAsync(Udid, TestContext.Current.CancellationToken);
        Assert.Equal(DeviceState.WaitingForTrust, (await NextAsync()).Device.State);

        await _time.WaitForTimerAsync(Timeout);
        _time.Advance(DeviceManager.PairPollInterval);

        Assert.Equal(PairingOutcome.Paired, await pairing.WaitAsync(Timeout, TestContext.Current.CancellationToken));
        Assert.Equal(DeviceState.Ready, (await NextAsync()).Device.State);
    }

    [Fact]
    public async Task Pairing_denied_sets_state_without_probing()
    {
        await AttachReadyAsync(Udid);
        var probes = _probe.Calls;
        _pairer.Steps.Enqueue(PairStep.Denied);

        var outcome = await _manager.PairAsync(Udid, TestContext.Current.CancellationToken).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(PairingOutcome.Denied, outcome);
        Assert.Equal(DeviceState.PairingDenied, (await NextAsync()).Device.State);
        await AssertNoEventAsync();
        Assert.Equal(probes, _probe.Calls);
    }

    [Fact]
    public async Task Pairing_times_out_when_nobody_answers()
    {
        await AttachReadyAsync(Udid);
        _pairer.Default = PairStep.Locked;

        var pairing = _manager.PairAsync(Udid, TestContext.Current.CancellationToken);
        Assert.Equal(DeviceState.Locked, (await NextAsync()).Device.State);
        await _time.WaitForTimerAsync(Timeout);
        _time.Advance(DeviceManager.PairTimeout);

        Assert.Equal(PairingOutcome.TimedOut, await pairing.WaitAsync(Timeout, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Second_pair_request_joins_the_running_one()
    {
        await AttachReadyAsync(Udid);
        _pairer.Default = PairStep.DialogShown;
        using var cts = new CancellationTokenSource();

        var first = _manager.PairAsync(Udid, cts.Token);
        var second = _manager.PairAsync(Udid, TestContext.Current.CancellationToken);
        Assert.Same(first, second);

        await cts.CancelAsync();
        Assert.Equal(PairingOutcome.Cancelled, await first.WaitAsync(Timeout, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(LockdownError.PasswordProtected, DeviceState.Locked)]
    [InlineData(LockdownError.PairingDialogResponsePending, DeviceState.WaitingForTrust)]
    [InlineData(LockdownError.UserDeniedPairing, DeviceState.PairingDenied)]
    [InlineData(LockdownError.MissingPairRecord, DeviceState.NotPaired)]
    [InlineData(LockdownError.InvalidHostId, DeviceState.NotPaired)]
    public void Pairing_errors_map_to_states(LockdownError error, DeviceState expected)
        => Assert.Equal(expected, LockdownProbe.MapPairingError(error));

    [Fact]
    public void Udid_is_redacted_in_logs()
        => Assert.Equal("…90ABCD", DeviceManager.Redact(Udid));

    [Fact]
    public async Task Recovery_device_is_added_without_probe()
    {
        _recovery.Raise(added: true, RecoveryMode.Recovery);

        var added = await NextAsync();
        Assert.Equal(DeviceChangeKind.Added, added.Kind);
        Assert.Equal(DeviceState.Recovery, added.Device.State);
        Assert.Equal(DeviceSnapshot.RecoveryKey(Ecid), added.Device.Udid);
        Assert.Equal("iPhone10,1", added.Device.ProductType);
        Assert.Equal(0x8015u, added.Device.Recovery?.ChipId);
        Assert.True(added.Device.IsInRecoveryOrDfu);
        await AssertNoEventAsync();
        Assert.Equal(0, _probe.Calls);
    }

    [Fact]
    public async Task Kis_is_reported_as_dfu()
    {
        _recovery.Raise(added: true, RecoveryMode.DfuKis);

        var added = await NextAsync();
        Assert.Equal(DeviceState.Dfu, added.Device.State);
        Assert.True(added.Device.Recovery?.IsKis);
    }

    [Fact]
    public async Task Refresh_does_not_probe_recovery_devices()
    {
        _recovery.Raise(added: true, RecoveryMode.Recovery);
        await NextAsync();

        _manager.Refresh(DeviceSnapshot.RecoveryKey(Ecid));
        await AssertNoEventAsync();
        Assert.Equal(0, _probe.Calls);
    }

    [Fact]
    public async Task Recovery_device_removed_after_debounce()
    {
        _recovery.Raise(added: true, RecoveryMode.Recovery);
        await NextAsync();

        _recovery.Raise(added: false, RecoveryMode.Recovery);
        await _time.WaitForTimerAsync(Timeout);
        _time.Advance(DeviceManager.RemoveDebounce + TimeSpan.FromMilliseconds(100));

        var removed = await NextAsync();
        Assert.Equal(DeviceChangeKind.Removed, removed.Kind);
        Assert.Empty(_manager.Devices);
    }

    [Fact]
    public async Task Switch_from_recovery_to_dfu_within_debounce_updates_the_entry()
    {
        _recovery.Raise(added: true, RecoveryMode.Recovery);
        await NextAsync();

        _recovery.Raise(added: false, RecoveryMode.Recovery);
        await _time.WaitForTimerAsync(Timeout);
        _recovery.Raise(added: true, RecoveryMode.Dfu);

        var updated = await NextAsync();
        Assert.Equal(DeviceChangeKind.Updated, updated.Kind);
        Assert.Equal(DeviceState.Dfu, updated.Device.State);

        _time.Advance(DeviceManager.RemoveDebounce + TimeSpan.FromMilliseconds(100));
        await AssertNoEventAsync();
        Assert.Single(_manager.Devices);
    }

    [Fact]
    public async Task Normal_and_recovery_devices_are_listed_side_by_side()
    {
        await AttachReadyAsync(Udid);
        _recovery.Raise(added: true, RecoveryMode.Dfu);
        await NextAsync();

        Assert.Equal([Udid, DeviceSnapshot.RecoveryKey(Ecid)], _manager.Devices.Select(d => d.Udid));
    }

    private async Task AttachReadyAsync(string udid)
    {
        _source.Raise(AttachEvent.Added, udid);
        Assert.Equal(DeviceChangeKind.Added, (await NextAsync()).Kind);
        Assert.Equal(DeviceState.Ready, (await NextAsync()).Device.State);
    }

    private async Task<DeviceChangedEventArgs> NextAsync()
    {
        using var cts = new CancellationTokenSource(Timeout);
        return await _events.Reader.ReadAsync(cts.Token);
    }

    private async Task AssertNoEventAsync()
    {
        // Give the loop real time to (wrongly) publish something.
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(_events.Reader.TryRead(out var unexpected), $"Unexpected event: {unexpected?.Kind} {unexpected?.Device.State}");
    }

    private sealed class FakeEventSource : IDeviceEventSource
    {
        public event Action<DeviceEvent>? EventReceived;

        public void Raise(AttachEvent kind, string udid, DeviceConnection connection = DeviceConnection.Usb)
            => EventReceived?.Invoke(new DeviceEvent(kind, udid, connection));

        public void Start()
        {
        }

        public void Dispose()
        {
        }
    }

    private const ulong Ecid = 0x1234_5678_9ABC;

    private sealed class FakeRecoverySource : IRecoveryEventSource
    {
        public event Action<RecoveryEvent>? EventReceived;

        public void Raise(bool added, RecoveryMode mode)
            => EventReceived?.Invoke(new RecoveryEvent(added, new RecoveryDeviceInfo(Ecid, mode, 0x8015, 0x02, "iPhone10,1", "d20ap", null)));

        public void Start()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeProbe : IDeviceProbe
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Func<string, CancellationToken, Task<ProbeResult>> Handler { get; set; } =
            (_, _) => Task.FromResult(new ProbeResult(DeviceState.Ready, ProductType: "iPhone10,1", ProductVersion: "16.7.16"));

        public Task<ProbeResult> ProbeAsync(string udid, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            return Handler(udid, cancellationToken);
        }
    }

    private sealed class FakePairer : IDevicePairer
    {
        public ConcurrentQueue<PairStep> Steps { get; } = new();

        public PairStep Default { get; set; } = PairStep.Failed;

        public Task<PairStep> TryPairAsync(string udid, CancellationToken cancellationToken)
            => Task.FromResult(Steps.TryDequeue(out var step) ? step : Default);
    }

    /// <summary>Lets tests wait until the debounce timer exists before advancing time.</summary>
    private sealed class SignalingTimeProvider : FakeTimeProvider
    {
        private readonly Channel<bool> _timerCreated = Channel.CreateUnbounded<bool>();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            _timerCreated.Writer.TryWrite(true);
            return timer;
        }

        public async Task WaitForTimerAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            await _timerCreated.Reader.ReadAsync(cts.Token);
        }
    }
}
