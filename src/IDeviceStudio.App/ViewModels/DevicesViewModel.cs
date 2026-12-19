using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Devices;

namespace IDeviceStudio.App.ViewModels;

/// <summary>Attached devices for the sidebar switcher and the pages. Lives on the UI thread.</summary>
public sealed partial class DevicesViewModel : ViewModelBase, IDisposable
{
    private readonly IDeviceManager _manager;
    private readonly IDeviceInfoService _info;
    private readonly IDeviceCatalog _catalog;
    private readonly IDevicePowerService _power;

    public DevicesViewModel(IDeviceManager manager, IDeviceInfoService info, IDeviceCatalog catalog, IDevicePowerService power)
    {
        _power = power;
        _manager = manager;
        _info = info;
        _catalog = catalog;

        // Subscribe first, then load the snapshot: events in between are merged by UDID.
        _manager.DeviceChanged += OnDeviceChanged;
        foreach (var device in _manager.Devices)
        {
            Upsert(device);
        }
    }

    public ObservableCollection<DeviceItemViewModel> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    public partial DeviceItemViewModel? Selected { get; set; }

    public bool HasDevices => Items.Count > 0;

    public bool HasSelection => Selected is not null;

    [RelayCommand]
    private void Retry(DeviceItemViewModel? device)
    {
        if (device is not null)
        {
            _manager.Refresh(device.Udid);
        }
    }

    /// <summary>Only on the user's click: shows "Trust This Computer?" and waits for the answer.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task PairAsync(DeviceItemViewModel? device)
    {
        if (device is null || device.IsPairing)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        device.BeginPairing(cts);
        try
        {
            device.EndPairing(await _manager.PairAsync(device.Udid, cts.Token).ConfigureAwait(true));
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            device.EndPairing(PairingOutcome.Cancelled);
        }
    }

    [RelayCommand]
    private static void CancelPairing(DeviceItemViewModel? device) => device?.CancelPairing();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task RestartAsync(DeviceItemViewModel? device)
        => RunPowerActionAsync(device, Strings.PowerRestarting, _power.RestartAsync, expectReturn: true);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ShutdownAsync(DeviceItemViewModel? device)
        => RunPowerActionAsync(device, Strings.PowerShuttingDown, _power.ShutdownAsync, expectReturn: false);

    /// <summary>
    /// Restarts into Recovery. The normal row stays as "Switching to recovery mode…" until the device
    /// shows up in Recovery (matched by ECID), then the Recovery row takes its place.
    /// </summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task EnterRecoveryAsync(DeviceItemViewModel? device)
    {
        if (device is null || !device.CanPowerAction)
        {
            return;
        }

        device.PowerMessage = Strings.PowerEnteringRecovery;
        device.IsPowerActionRunning = true;

        // Expect the switch before sending it: the Recovery entry can show up (and the normal one
        // drop off) before the request returns, older devices often reboot without answering at all.
        device.ExpectTransition(DeviceTransition.EnteringRecovery, ecid: null);
        var accepted = true;
        try
        {
            var ecid = await _power.EnterRecoveryAsync(device.Udid).ConfigureAwait(true);
            if (device.ExpectsReturn && ecid is not null)
            {
                device.ExpectTransition(DeviceTransition.EnteringRecovery, ecid);
            }
        }
#pragma warning disable CA1031 // Any failure means "not accepted" unless the device is switching anyway.
        catch (Exception)
#pragma warning restore CA1031
        {
            accepted = false;
        }

        await UndoIfStillThereAsync(device, accepted ? Strings.PowerNoEffect : Strings.PowerFailed).ConfigureAwait(true);
    }

    /// <summary>Boots a device in Recovery normally. The row stays as "Restarting…" until a normal device appears.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ExitRecoveryAsync(DeviceItemViewModel? device)
    {
        if (device is null || !device.CanExitRecovery || device.Snapshot.Recovery is not { } recovery)
        {
            return;
        }

        device.PowerMessage = Strings.PowerExitingRecovery;
        device.IsPowerActionRunning = true;
        try
        {
            await _power.ExitRecoveryAsync(recovery.Ecid).ConfigureAwait(true);
            device.ExpectTransition(DeviceTransition.ExitingRecovery, recovery.Ecid);
            await UndoIfStillThereAsync(device, Strings.ExitRecoveryFailed).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // Any failure gets the same advice (replug, try again).
        catch (Exception)
#pragma warning restore CA1031
        {
            device.PowerMessage = Strings.ExitRecoveryFailed;
            device.IsPowerActionRunning = false;
        }
    }

    /// <summary>The device should drop off within seconds; if it is still there, the request had no effect.</summary>
    private static async Task UndoIfStillThereAsync(DeviceItemViewModel device, string message)
    {
        await Task.Delay(PowerActionTimeout).ConfigureAwait(true);
        if (device.IsPowerActionRunning && !device.IsRestarting)
        {
            device.CancelTransition();
            device.IsPowerActionRunning = false;
            device.PowerMessage = message;
        }
    }

    // The device drops off the bus afterwards. After a restart it is kept as "Restarting…" until it
    // is back (see Remove); after a shutdown it simply goes away.
    private static async Task RunPowerActionAsync(DeviceItemViewModel? device, string progress, Func<string, CancellationToken, Task> action, bool expectReturn)
    {
        if (device is null || !device.CanPowerAction)
        {
            return;
        }

        device.PowerMessage = progress;
        device.IsPowerActionRunning = true;
        try
        {
            await action(device.Udid, CancellationToken.None).ConfigureAwait(true);
            if (expectReturn)
            {
                device.ExpectTransition(DeviceTransition.Restart, ecid: null);
            }

            // Seen on iPad mini 5 (iOS 26): the request is acknowledged but silently ignored (likely
            // locked since the last boot). Don't leave the page stuck: undo if the device stays.
            await Task.Delay(PowerActionTimeout).ConfigureAwait(true);
            if (device.IsPowerActionRunning && !device.IsRestarting)
            {
                device.CancelTransition();
                device.IsPowerActionRunning = false;
                device.PowerMessage = Strings.PowerNoEffect;
            }
        }
#pragma warning disable CA1031 // Any failure means "not accepted"; details are not actionable for the user.
        catch (Exception)
#pragma warning restore CA1031
        {
            device.PowerMessage = Strings.PowerFailed;
            device.IsPowerActionRunning = false;
        }
    }

    public void Dispose() => _manager.DeviceChanged -= OnDeviceChanged;

    // Raised on the device manager loop; never block it.
    private void OnDeviceChanged(object? sender, DeviceChangedEventArgs e)
        => Dispatcher.UIThread.Post(() =>
        {
            if (e.Kind == DeviceChangeKind.Removed)
            {
                Remove(e.Device.Udid);
            }
            else
            {
                Upsert(e.Device);
            }
        });

    /// <summary>The device normally drops off within ~5 s of an accepted restart/shutdown.</summary>
    private static readonly TimeSpan PowerActionTimeout = TimeSpan.FromSeconds(30);

    /// <summary>A restart takes ~40 s (iPad mini 5, iOS 26); give slow or old devices plenty of room.</summary>
    private static readonly TimeSpan RestartTimeout = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Entries whose row was handed to the same device in its new mode before the old entry was
    /// reported gone. Late updates for them must not bring the old row back.
    /// </summary>
    private readonly Dictionary<string, DateTimeOffset> _handedOff = [];

    /// <summary>After this, a handed-off entry that reports in again counts as a new connection.</summary>
    private static readonly TimeSpan HandoffGrace = TimeSpan.FromMinutes(2);

    private void Upsert(DeviceSnapshot snapshot)
    {
        if (_handedOff.TryGetValue(snapshot.Udid, out var handedOffAt))
        {
            if (DateTimeOffset.UtcNow - handedOffAt < HandoffGrace)
            {
                return;
            }

            _handedOff.Remove(snapshot.Udid);
        }

        var existing = Items.FirstOrDefault(i => i.Udid == snapshot.Udid);
        if (existing is not null)
        {
            if (existing.IsRestarting)
            {
                // Back after a restart: a fresh start for this row.
                existing.EndRestart();
            }

            existing.Snapshot = snapshot;
            LoadDetailsIfNeeded(existing);
            return;
        }

        var item = new DeviceItemViewModel(snapshot, _catalog);
        if (FindHandoff(snapshot) is { } placeholder)
        {
            // The same device in its new mode: take over the placeholder's place and selection.
            var index = Items.IndexOf(placeholder);
            var wasSelected = Selected == placeholder;
            if (!placeholder.IsRestarting)
            {
                // The new mode reported in before the old entry left: ignore the old one's late events.
                _handedOff[placeholder.Udid] = DateTimeOffset.UtcNow;
            }

            placeholder.CancelTransition();
            Items[index] = item;
            if (wasSelected)
            {
                Selected = item;
            }

            LoadDetailsIfNeeded(item);
            return;
        }

        Items.Add(item);
        Selected ??= item;
        OnPropertyChanged(nameof(HasDevices));
        LoadDetailsIfNeeded(item);
    }

    /// <summary>
    /// A row waiting for its device to come back in another mode. Recovery entries are matched by ECID.
    /// A device leaving Recovery comes back under a UDID that is not derivable from the ECID on older
    /// models, so the first new normal device takes the place of a row that is leaving Recovery.
    /// </summary>
    private DeviceItemViewModel? FindHandoff(DeviceSnapshot snapshot) => snapshot.Recovery is { } recovery
        ? Items.FirstOrDefault(i => i.ExpectsReturn && i.Transition == DeviceTransition.EnteringRecovery
            && (i.TransitionEcid is { } ecid ? ecid == recovery.Ecid : i.Snapshot.ProductType == snapshot.ProductType))
        // Leaving Recovery: the Recovery entry is always gone first (iOS boots for a while), and
        // requiring that keeps another phone plugged in meanwhile from taking over the row.
        : Items.FirstOrDefault(i => i.IsRestarting && i.Transition == DeviceTransition.ExitingRecovery);

    private void LoadDetailsIfNeeded(DeviceItemViewModel item)
    {
        if (item.IsOk && item.Details is null && !item.IsLoadingDetails && !item.DetailsFailed)
        {
            _ = LoadDetailsAsync(item);
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task RefreshDetailsAsync(DeviceItemViewModel? device)
    {
        if (device is not null && device.IsOk && !device.IsLoadingDetails)
        {
            await LoadDetailsAsync(device).ConfigureAwait(true);
        }
    }

    /// <summary>How often to look again while the device waits for its first unlock after a restart.</summary>
    private static readonly TimeSpan UnlockPollInterval = TimeSpan.FromSeconds(5);

    /// <summary>Picks up the battery values once the user unlocks; stops when the device leaves.</summary>
    private async Task ReloadWhenUnlockedAsync(DeviceItemViewModel item)
    {
        await Task.Delay(UnlockPollInterval).ConfigureAwait(true);
        if (Items.Contains(item) && item.IsOk && !item.IsLoadingDetails && item.BatteryNeedsUnlock)
        {
            await LoadDetailsAsync(item).ConfigureAwait(true);
        }
    }

    private async Task LoadDetailsAsync(DeviceItemViewModel item)
    {
        item.IsLoadingDetails = true;
        try
        {
            var details = await _info.ReadDetailsAsync(item.Udid).ConfigureAwait(true);
            item.SetDetails(details);
            if (details.BatteryDetailsNeedUnlock)
            {
                _ = ReloadWhenUnlockedAsync(item);
            }
        }
#pragma warning disable CA1031 // Any native/lockdown failure only means "details not available" in the UI.
        catch (Exception)
#pragma warning restore CA1031
        {
            item.SetDetailsFailed();
        }
        finally
        {
            item.IsLoadingDetails = false;
        }
    }

    private void Remove(string udid)
    {
        _handedOff.Remove(udid);
        var existing = Items.FirstOrDefault(i => i.Udid == udid);
        if (existing is null)
        {
            return;
        }

        // Restart the user asked for: keep the row as "Restarting…" instead of "No device connected".
        if (existing.ExpectsReturn && !existing.IsRestarting)
        {
            existing.BeginRestart();
            _ = ForgetIfNotBackAsync(existing);
            return;
        }

        RemoveItem(existing);
    }

    private async Task ForgetIfNotBackAsync(DeviceItemViewModel item)
    {
        await Task.Delay(RestartTimeout).ConfigureAwait(true);
        if (item.IsRestarting && Items.Contains(item))
        {
            RemoveItem(item);
        }
    }

    private void RemoveItem(DeviceItemViewModel existing)
    {
        Items.Remove(existing);
        if (Selected == existing)
        {
            Selected = Items.FirstOrDefault();
        }

        OnPropertyChanged(nameof(HasDevices));
    }
}

/// <summary>One device row / page header. All texts come from <see cref="Strings"/>.</summary>
public sealed partial class DeviceItemViewModel(DeviceSnapshot snapshot, IDeviceCatalog catalog) : ViewModelBase
{
    private static readonly CompositeFormat s_batteryFormat = CompositeFormat.Parse(Strings.BatteryLevelFormat);
    private static readonly CompositeFormat s_legacyFormat = CompositeFormat.Parse(Strings.DeviceLegacyFormat);

    private static readonly CompositeFormat s_jailbreakFormat = CompositeFormat.Parse(Strings.DeviceJailbreakFormat);

    private static readonly CompositeFormat s_storageUsedFormat = CompositeFormat.Parse(Strings.StorageUsedFormat);
    private static readonly CompositeFormat s_storageFreeFormat = CompositeFormat.Parse(Strings.StorageFreeFormat);
    private static readonly CompositeFormat s_gigabytesFormat = CompositeFormat.Parse(Strings.SizeGigabytesFormat);
    private static readonly CompositeFormat s_capacityFormat = CompositeFormat.Parse(Strings.BatteryCapacityFormat);
    private static readonly CompositeFormat s_percentFormat = CompositeFormat.Parse(Strings.PercentFormat);
    private static readonly CompositeFormat s_temperatureFormat = CompositeFormat.Parse(Strings.TemperatureFormat);

    // UI language is fixed per process (switching needs a restart), so the parsed format can be cached.
    private static readonly CompositeFormat s_subtitleFormat = CompositeFormat.Parse(Strings.DeviceSubtitleFormat);
    private static readonly CompositeFormat s_accessibleFormat = CompositeFormat.Parse(Strings.AccessibleDeviceFormat);
    private static readonly CompositeFormat s_modeSubtitleFormat = CompositeFormat.Parse(Strings.DeviceModeSubtitleFormat);

    [ObservableProperty]
    public partial DeviceSnapshot Snapshot { get; set; } = snapshot;

    public string Udid => Snapshot.Udid;

    // TODO(device-db): marketing name from the offline device database (ProductType + ModelNumber).
    private static readonly CompositeFormat s_headerFormat = CompositeFormat.Parse(Strings.DeviceHeaderFormat);

    /// <summary>From the offline device database; null for devices newer than the bundled data.</summary>
    public DeviceModelInfo? Model => catalog.Find(Snapshot.ProductType);

    /// <summary>Everyday model name ("iPhone 8"); falls back to the ProductType.</summary>
    public string? ModelShortName => Model?.ShortName ?? Snapshot.ProductType;

    public string Title => Snapshot.DeviceName ?? ModelShortName ?? Strings.DeviceUnknownName;

    /// <summary>Under the page title: model and capacity, e.g. "iPad mini (5th generation) · 64 GB".</summary>
    public string HeaderSubtitle => (ModelShortName, CapacityText) switch
    {
        (null, _) => string.Empty,
        (var model, "–") => model,
        (var model, var capacity) => string.Format(CultureInfo.CurrentCulture, s_headerFormat, model, capacity),
    };

    public string ModelName => Model?.Name ?? Snapshot.ProductType ?? "–";

    public string Chip => Model?.Chip ?? "–";

    public string CapacityText => Details?.CapacityGigabytes is { } gb ? FormatGigabytes(gb) : "–";

    public string Subtitle => ModelShortName is null
        ? StateText
        : Snapshot.IsInRecoveryOrDfu || IsRestarting
            ? string.Format(CultureInfo.CurrentCulture, s_modeSubtitleFormat, ModelShortName, StateText)
        : Snapshot.ProductVersion is null
            ? ModelShortName
            : string.Format(CultureInfo.CurrentCulture, s_subtitleFormat, ModelShortName, Snapshot.ProductVersion);

    /// <summary>Set once a restart was accepted: the next removal is expected and temporary.</summary>
    public bool ExpectsReturn { get; private set; }

    /// <summary>What the device is doing while it is gone (valid while <see cref="ExpectsReturn"/>).</summary>
    public DeviceTransition Transition { get; private set; }

    /// <summary>ECID to recognize the device when it comes back in another mode.</summary>
    public ulong? TransitionEcid { get; private set; }

    internal void ExpectTransition(DeviceTransition transition, ulong? ecid)
    {
        ExpectsReturn = true;
        Transition = transition;
        TransitionEcid = ecid;
    }

    internal void CancelTransition()
    {
        ExpectsReturn = false;
        TransitionEcid = null;
    }

    /// <summary>Gone from USB after a restart, waiting to come back. Overrides the (stale) snapshot state.</summary>
    public bool IsRestarting { get; private set; }

    internal void BeginRestart()
    {
        IsRestarting = true;
        PowerMessage = null;
        Details = null;
        OnPropertyChanged(string.Empty);
    }

    internal void EndRestart()
    {
        IsRestarting = false;
        CancelTransition();
        IsPowerActionRunning = false;
        PowerMessage = null;
        DetailsFailed = false;
        OnPropertyChanged(string.Empty);
    }

    public string StateText => IsRestarting
        ? Transition == DeviceTransition.EnteringRecovery ? Strings.StateEnteringRecovery : Strings.StateRestarting
        : Snapshot.State switch
    {
        DeviceState.Recovery => Strings.StateRecovery,
        DeviceState.Dfu => Strings.StateDfu,
        DeviceState.Restoring => Strings.StateRestoring,
        DeviceState.Connecting => Strings.StateConnecting,
        DeviceState.Ready => Strings.StateReady,
        DeviceState.NotPaired => Strings.StateNotPaired,
        DeviceState.WaitingForTrust => Strings.StateWaitingForTrust,
        DeviceState.Locked => Strings.StateLocked,
        DeviceState.PairingDenied => Strings.StatePairingDenied,
        _ => Strings.StateError,
    };

    public string? Hint => IsRestarting
        ? Transition == DeviceTransition.EnteringRecovery ? Strings.HintEnteringRecovery : Strings.HintRestarting
        : Snapshot.State switch
    {
        DeviceState.Recovery => Strings.HintRecovery,
        DeviceState.Dfu => Strings.HintDfu,
        DeviceState.Restoring => Strings.HintRestoring,
        DeviceState.Connecting => Strings.HintConnecting,
        DeviceState.Ready => null,
        DeviceState.NotPaired => Strings.HintNotPaired,
        DeviceState.WaitingForTrust => Strings.HintWaitingForTrust,
        DeviceState.Locked => Strings.HintLocked,
        DeviceState.PairingDenied => Strings.HintPairingDenied,
        _ => Strings.HintError,
    };

    public bool HasHint => Hint is not null;

    /// <summary>Name for screen readers (UI Automation), e.g. "iPhone 8, Connected".</summary>
    public string AccessibleName => string.Format(CultureInfo.CurrentCulture, s_accessibleFormat, Title, StateText);

    /// <summary>Technical error text, only under "Show details".</summary>
    public string? ErrorDetails => Snapshot.Error;

    public bool HasErrorDetails => !string.IsNullOrEmpty(Snapshot.Error);

    // While restarting every tone is off: the status dot shows the neutral gray.
    public bool IsOk => !IsRestarting && Snapshot.State == DeviceState.Ready;

    public bool IsAttention => !IsRestarting && Snapshot.State is DeviceState.NotPaired or DeviceState.WaitingForTrust or DeviceState.Locked
        or DeviceState.Recovery or DeviceState.Dfu or DeviceState.Restoring;

    public bool IsError => !IsRestarting && Snapshot.State is DeviceState.Error or DeviceState.PairingDenied;

    /// <summary>"Try again" re-reads the device; for trust problems the pair button is the way out.</summary>
    public bool CanRetry => !IsRestarting && Snapshot.State == DeviceState.Error && !IsPairing;

    /// <summary>
    /// Not after "Don't Trust": iOS answers every further request with a denial until the cable is reconnected
    /// (iPhone 8, iOS 16), so the hint asks for that instead. Reconnecting starts over at NotPaired.
    /// </summary>
    public bool CanPair => !IsPairing && !IsRestarting
        && Snapshot.State is DeviceState.NotPaired or DeviceState.WaitingForTrust or DeviceState.Locked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPair), nameof(CanRetry))]
    public partial bool IsPairing { get; private set; }

    /// <summary>Feedback after a pairing attempt that did not end in a clear device state.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPairingMessage))]
    public partial string? PairingMessage { get; private set; }

    public bool HasPairingMessage => PairingMessage is not null;

    private CancellationTokenSource? _pairingCancellation;

    internal void BeginPairing(CancellationTokenSource cancellation)
    {
        _pairingCancellation = cancellation;
        PairingMessage = null;
        IsPairing = true;
    }

    internal void EndPairing(PairingOutcome outcome)
    {
        _pairingCancellation = null;
        IsPairing = false;
        PairingMessage = outcome switch
        {
            PairingOutcome.TimedOut => Strings.PairingTimedOut,
            PairingOutcome.Failed => Strings.PairingFailed,
            _ => null,
        };
    }

    internal void CancelPairing() => _pairingCancellation?.Cancel();

    // ---- Restart / shut down ----

    /// <summary>Set once a restart/shutdown was sent: further actions make no sense until reconnect.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPowerAction), nameof(CanExitRecovery), nameof(CanRestart))]
    public partial bool IsPowerActionRunning { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPowerMessage))]
    public partial string? PowerMessage { get; set; }

    public bool HasPowerMessage => PowerMessage is not null;

    public bool CanPowerAction => IsOk && !IsPowerActionRunning;

    /// <summary>Below the supported minimum (iOS 3): basics only, see <see cref="DeviceSupport"/>.</summary>
    public bool IsLegacy => !Snapshot.IsInRecoveryOrDfu && DeviceSupport.IsBelowMinimum(Snapshot.ProductVersion);

    public string LegacyHint => string.Format(CultureInfo.CurrentCulture, s_legacyFormat, Snapshot.ProductVersion, DeviceSupport.MinimumIosMajor);

    /// <summary>Restart and shut down: iOS 3 has no diagnostics_relay to ask.</summary>
    public bool CanRestart => CanPowerAction && !IsLegacy;

    /// <summary>Recovery and DFU: no lockdown, so no details, iOS version or trust.</summary>
    public bool IsRecoveryOrDfu => !IsRestarting && Snapshot.IsInRecoveryOrDfu;

    public bool HasSystemVersion => !Snapshot.IsInRecoveryOrDfu;

    /// <summary>Recovery only: DFU (incl. KIS) can be left only by a forced restart on the device.</summary>
    public bool CanExitRecovery => !IsRestarting && !IsPowerActionRunning
        && Snapshot.State == DeviceState.Recovery && Snapshot.Recovery?.IsKis != true;

    /// <summary>The guide works from normal mode and Recovery, trusted or not.</summary>
    public bool CanOpenDfuGuide => !IsRestarting && !IsPowerActionRunning && !IsLegacy
        && Snapshot.State is not (DeviceState.Dfu or DeviceState.Restoring or DeviceState.Connecting);

    // ---- Details (trusted devices only) ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetailsLoading))]
    public partial bool IsLoadingDetails { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDetailsFailed))]
    public partial bool DetailsFailed { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetails), nameof(ShowDetailsLoading))]
    public partial DeviceDetails? Details { get; private set; }

    public bool HasDetails => Details is not null && IsOk;

    public bool ShowDetailsLoading => IsLoadingDetails && Details is null;

    public bool ShowDetailsFailed => DetailsFailed && IsOk;

    public bool BatteryNeedsUnlock => Details?.BatteryDetailsNeedUnlock == true;

    internal void SetDetails(DeviceDetails details)
    {
        DetailsFailed = false;
        Details = details;
        OnPropertyChanged(string.Empty); // all formatted detail texts below
    }

    internal void SetDetailsFailed()
    {
        Details = null;
        DetailsFailed = true;
    }

    public string SerialNumber => Details?.SerialNumber ?? "–";

    public bool HasImei => Details?.Imei is not null;

    public string Imei => Details?.Imei ?? "–";

    public bool HasImei2 => Details?.Imei2 is not null;

    public string Imei2 => Details?.Imei2 ?? "–";

    public string ModelNumber => Details?.FullModelNumber ?? "–";

    /// <summary>Only older serials (until 2021) carry the manufacturing week.</summary>
    public bool HasManufactureDate => ManufactureDate is not null;

    private DateOnly? ManufactureDate => SerialNumberDate.TryDecode(Details?.SerialNumber, Model?.Year);

    public string ManufactureDateText => ManufactureDate is { } date
        ? date.ToString("MMMM yyyy", CultureInfo.CurrentCulture)
        : "–";

    public bool HasJailbreakSigns => Details?.JailbreakSigns is { Count: > 0 };

    public string JailbreakText => HasJailbreakSigns
        ? string.Format(CultureInfo.CurrentCulture, s_jailbreakFormat, string.Join(", ", Details!.JailbreakSigns))
        : string.Empty;

    public string Activation => Details?.ActivationState switch
    {
        null => "–",
        "Activated" or "FactoryActivated" => Strings.ActivationActivated,
        "Unactivated" => Strings.ActivationNotActivated,
        var raw => raw,
    };

    public string WifiAddress => Details?.WifiAddress ?? "–";

    public string BluetoothAddress => Details?.BluetoothAddress ?? "–";

    public bool HasStorage => Details?.StorageTotal is > 0 && Details.StorageUsed is not null;

    public double StorageUsedPercent => HasStorage ? 100.0 * Details!.StorageUsed!.Value / Details.StorageTotal!.Value : 0;

    public string StorageUsedText => HasStorage
        ? string.Format(CultureInfo.CurrentCulture, s_storageUsedFormat, FormatSize(Details!.StorageUsed!.Value), FormatSize(Details.StorageTotal!.Value))
        : "–";

    public string StorageFreeText => Details?.StorageAvailable is { } free
        ? string.Format(CultureInfo.CurrentCulture, s_storageFreeFormat, FormatSize(free))
        : string.Empty;

    public bool HasBattery => Details?.BatteryLevel is not null;

    public string BatteryText => Details?.BatteryLevel is { } level
        ? string.Format(CultureInfo.CurrentCulture, s_batteryFormat, level, Details.BatteryCharging == true ? Strings.BatteryCharging : Strings.BatteryNotCharging)
        : "–";

    public string BatteryHealthText => Details?.BatteryHealthPercent is { } health
        ? string.Format(CultureInfo.CurrentCulture, s_percentFormat, health)
        : "–";

    public bool HasBatteryCapacity => Details?.BatteryFullChargeCapacity is not null && Details.BatteryDesignCapacity is not null;

    public string BatteryCapacityText => HasBatteryCapacity
        ? string.Format(CultureInfo.CurrentCulture, s_capacityFormat, Details!.BatteryFullChargeCapacity, Details.BatteryDesignCapacity)
        : string.Empty;

    public string BatteryCyclesText => Details?.BatteryCycleCount?.ToString(CultureInfo.CurrentCulture) ?? "–";

    public string BatteryTemperatureText => Details?.BatteryTemperatureCelsius is { } celsius
        ? string.Format(CultureInfo.CurrentCulture, s_temperatureFormat, celsius.ToString("0.#", CultureInfo.CurrentCulture))
        : "–";

    // ---- Port & power ----

    public bool HasPower => Details?.Power is not null;

    public string PortText => Details?.Power is { } power
        ? string.Join(" · ", new[] { power.PortType ?? DockPortFallback, power.UsbGeneration }.Where(t => t is not null)) is { Length: > 0 } text ? text : "–"
        : "–";

    /// <summary>30-pin devices report no port entry at all (iPhone 4S, iOS 9); the model tells it.</summary>
    private string? DockPortFallback => DevicePorts.HasDockConnector(Snapshot.ProductType) ? Strings.PortDockConnector : null;

    public string PowerSourceText => Details?.Power switch
    {
        null => "–",
        { IsWireless: true } => Strings.PowerSourceWireless,
        { ExternalConnected: false } => Strings.PowerSourceNone,
        { AdapterKind: { } kind } when kind.Contains("host", StringComparison.OrdinalIgnoreCase) => Strings.PowerSourceComputer,
        { AdapterKind: { } kind } when kind.Contains("pd", StringComparison.OrdinalIgnoreCase) => Strings.PowerSourcePd,
        { AdapterKind: { } kind } when kind.Contains("brick", StringComparison.OrdinalIgnoreCase) || kind.Contains("charger", StringComparison.OrdinalIgnoreCase) => Strings.PowerSourceAdapter,
        { AdapterKind: { } kind } => kind,
        _ => "–",
    };

    public string? PowerRatingText => Details?.Power is { ExternalConnected: not false } power
        && string.Join(" · ", new[]
        {
            power.AdapterWatts is { } w ? string.Create(CultureInfo.CurrentCulture, $"{w} W") : null,
            power.AdapterVoltageMillivolts is { } mv ? string.Create(CultureInfo.CurrentCulture, $"{mv / 1000.0:0.#} V") : null,
            power.AdapterCurrentMilliamps is { } ma ? string.Create(CultureInfo.CurrentCulture, $"{ma} mA") : null,
        }.Where(t => t is not null)) is { Length: > 0 } text
        ? text
        : null;

    public bool HasPowerRating => PowerRatingText is not null;

    public string? AdapterNameText => Details?.Power is { ExternalConnected: not false } power
        && string.Join(" · ", new[] { power.AdapterName, power.AdapterManufacturer }.Where(t => t is not null).Distinct()) is { Length: > 0 } text
        ? text
        : null;

    public bool HasAdapterName => AdapterNameText is not null;

    public string ChargingStateText => Details?.Power switch
    {
        { IsCharging: true } => Strings.PowerCharging,
        { ExternalConnected: true } => Strings.PowerConnectedNotCharging,
        { ExternalConnected: false } => Strings.PowerOnBattery,
        _ => "–",
    };

    public string FindMyText => Details?.FindMy switch
    {
        FindMyStatus.On => Strings.FindMyOn,
        FindMyStatus.Off => Strings.FindMyOff,
        _ => Strings.FindMyUnknown,
    };

    public string? FindMyHint => Details?.FindMy switch
    {
        FindMyStatus.On => Strings.FindMyOnHint,
        FindMyStatus.Off => null,
        _ => Strings.FindMyUnknownHint,
    };

    public bool HasFindMyHint => FindMyHint is not null;

    public bool FindMyIsOn => Details?.FindMy == FindMyStatus.On;

    public bool FindMyIsOff => Details?.FindMy == FindMyStatus.Off;

    private static string FormatGigabytes(int gigabytes)
        => string.Format(CultureInfo.CurrentCulture, s_gigabytesFormat, gigabytes.ToString(CultureInfo.CurrentCulture));

    /// <summary>Decimal units like Apple and the box: 64 GB, 1000 GB.</summary>
    private static string FormatSize(long bytes)
    {
        var gb = bytes / 1_000_000_000.0;
        var value = gb >= 100 ? gb.ToString("0", CultureInfo.CurrentCulture) : gb.ToString("0.#", CultureInfo.CurrentCulture);
        return string.Format(CultureInfo.CurrentCulture, s_gigabytesFormat, value);
    }

    public bool NeedsTrust => !IsRestarting && Snapshot.State is DeviceState.NotPaired or DeviceState.WaitingForTrust or DeviceState.Locked or DeviceState.PairingDenied;

    public string ProductType => Snapshot.ProductType ?? "–";

    public string ProductVersion => Snapshot.ProductVersion ?? "–";

    public string BuildVersion => Snapshot.BuildVersion ?? "–";

    public string HardwareModel => Snapshot.HardwareModel ?? "–";

    public string DeviceClass => Snapshot.DeviceClass ?? "–";

    // Every derived property depends on the snapshot: refresh all bindings at once.
    partial void OnSnapshotChanged(DeviceSnapshot value)
    {
        if (value.State == DeviceState.Ready)
        {
            PairingMessage = null;
        }
        else
        {
            // Trust lost or device in trouble: details may be stale; read again once Ready.
            Details = null;
            DetailsFailed = false;
        }

        OnPropertyChanged(string.Empty);
    }
}

/// <summary>Why a device row is waiting for its device to come back.</summary>
public enum DeviceTransition
{
    Restart,
    EnteringRecovery,
    ExitingRecovery,
}
