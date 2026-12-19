using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Devices;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

public enum DfuGuidePhase
{
    Setup,
    GetReady,
    Running,
    Succeeded,
    Failed,
}

public enum DfuFailure
{
    /// <summary>Landed in Recovery: Power held too long, or the second button released too early.</summary>
    Recovery,

    /// <summary>The device booted normally: the second button was released too early or not registered.</summary>
    Booted,

    /// <summary>No DFU device showed up in time.</summary>
    NothingSeen,

    /// <summary>The device stayed on: the button sequence did not trigger a restart.</summary>
    NoRestart,
}

/// <summary>One choice of the layout picker (unknown device type).</summary>
public sealed record DfuLayoutChoice(DfuLayout Layout, string Name);

/// <summary>
/// Step-by-step DFU guide. The timing does not depend on the user counting: the app watches the device, moves
/// on when it restarts (disconnects) and ends when a DFU device appears. Reads nothing personal; the ECID is
/// only used locally to recognise the device again.
/// </summary>
public sealed partial class DfuGuideViewModel : ViewModelBase, IDisposable
{
    private const double GetReadySeconds = 3;

    private static readonly CompositeFormat s_secondsFormat = CompositeFormat.Parse(Strings.DfuSecondsFormat);
    private static readonly CompositeFormat s_stepFormat = CompositeFormat.Parse(Strings.DfuStepFormat);

    private readonly IDeviceManager _devices;
    private readonly IDeviceInfoService _info;
    private readonly ILogger<DfuGuideViewModel> _logger;
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _ticker;
    private readonly StringBuilder _details = new();

    private IReadOnlyList<DfuStep> _steps = [];
    private string? _targetKey;
    private string? _productType;
    private ulong? _ecid;
    private TimeSpan _stepStart;
    private TimeSpan? _disconnectedAt;
    private TimeSpan _runStart;
    private int _attempt;
    private bool _targetVisible;

    public DfuGuideViewModel(IDeviceManager devices, IDeviceInfoService info, ILogger<DfuGuideViewModel> logger)
    {
        _devices = devices;
        _info = info;
        _logger = logger;
        _ticker = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => Tick());
        LayoutChoices =
        [
            new(DfuLayout.HomeButton, Strings.DfuLayoutHomeButton),
            new(DfuLayout.VolumeDown, Strings.DfuLayoutVolumeDown),
            new(DfuLayout.SideButton, Strings.DfuLayoutSideButton),
            new(DfuLayout.TopButton, Strings.DfuLayoutTopButton),
        ];
    }

    /// <summary>Raised when the guide is closed.</summary>
    public event EventHandler? Closed;

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    public string DeviceName { get; private set; } = string.Empty;

    // ---- Setup ----

    public IReadOnlyList<DfuLayoutChoice> LayoutChoices { get; }

    /// <summary>Unknown model: the user picks the button layout.</summary>
    public bool NeedsLayoutChoice { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLayout), nameof(Overview), nameof(IsTablet), nameof(IsPhone), nameof(HasHome))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial DfuLayoutChoice? SelectedLayout { get; set; }

    public bool HasLayout => SelectedLayout is not null;

    private DfuLayout Layout => SelectedLayout?.Layout ?? DfuLayout.SideButton;

    /// <summary>All steps as numbered text, to read before starting.</summary>
    public IReadOnlyList<string> Overview => SelectedLayout is null
        ? []
        : [.. new[] { Strings.DfuOverviewConnect }.Concat(DfuGuide.StepsFor(Layout).Select(StepText))
            .Select((text, i) => string.Create(CultureInfo.CurrentCulture, $"{i + 1}. {text}"))];

    // ---- Running ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSetup), nameof(IsGetReady), nameof(IsRunning), nameof(IsSucceeded), nameof(IsFailed), nameof(ShowPicture))]
    public partial DfuGuidePhase Phase { get; private set; }

    public bool IsSetup => Phase == DfuGuidePhase.Setup;

    public bool IsGetReady => Phase == DfuGuidePhase.GetReady;

    public bool IsRunning => Phase == DfuGuidePhase.Running;

    public bool IsSucceeded => Phase == DfuGuidePhase.Succeeded;

    public bool IsFailed => Phase == DfuGuidePhase.Failed;

    public bool ShowPicture => Phase is DfuGuidePhase.Setup or DfuGuidePhase.GetReady or DfuGuidePhase.Running;

    [ObservableProperty]
    public partial int StepIndex { get; private set; }

    [ObservableProperty]
    public partial string StepCounter { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string Instruction { get; private set; } = string.Empty;

    /// <summary>"Release the side button now": shown prominently right after the restart.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReleaseHint))]
    public partial string? ReleaseHint { get; private set; }

    public bool HasReleaseHint => ReleaseHint is not null;

    [ObservableProperty]
    public partial string SecondsText { get; private set; } = string.Empty;

    /// <summary>Only timed steps have a known end.</summary>
    [ObservableProperty]
    public partial bool IsTimed { get; private set; }

    [ObservableProperty]
    public partial double StepPercent { get; private set; }

    [ObservableProperty]
    public partial DeviceButtons ActiveButtons { get; private set; }

    public bool PowerActive => ActiveButtons.HasFlag(DeviceButtons.Power);

    public bool HomeActive => ActiveButtons.HasFlag(DeviceButtons.Home);

    public bool VolumeUpActive => ActiveButtons.HasFlag(DeviceButtons.VolumeUp);

    public bool VolumeDownActive => ActiveButtons.HasFlag(DeviceButtons.VolumeDown);

    public bool IsTablet => _productType?.StartsWith("iPad", StringComparison.Ordinal) == true || Layout == DfuLayout.TopButton;

    public bool IsPhone => !IsTablet;

    /// <summary>iPhone 7 has one too (not a real button, not used for DFU).</summary>
    public bool HasHome => Layout is DfuLayout.HomeButton or DfuLayout.VolumeDown;

    // ---- Result ----

    [ObservableProperty]
    public partial string ResultText { get; private set; } = string.Empty;

    /// <summary>Timings of the attempt (when the device restarted, when it reappeared), for "Show details".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetails))]
    public partial string DetailsText { get; private set; } = string.Empty;

    public bool HasDetails => DetailsText.Length > 0;

    public void Open(DeviceItemViewModel device)
    {
        ArgumentNullException.ThrowIfNull(device);
        var snapshot = device.Snapshot;
        _targetKey = snapshot.Udid;
        _productType = snapshot.ProductType;
        _ecid = snapshot.Recovery?.Ecid;
        _attempt = 0;
        _details.Clear();
        DetailsText = string.Empty;
        DeviceName = device.Title;
        OnPropertyChanged(nameof(DeviceName));

        var layout = DfuGuide.LayoutFor(snapshot.ProductType);
        NeedsLayoutChoice = layout is null;
        OnPropertyChanged(nameof(NeedsLayoutChoice));
        SelectedLayout = layout is { } known ? LayoutChoices.First(c => c.Layout == known) : null;
        OnPropertyChanged(nameof(IsTablet));
        OnPropertyChanged(nameof(IsPhone));
        ActiveButtons = DeviceButtons.None;
        Phase = DfuGuidePhase.Setup;
        IsOpen = true;

        if (_ecid is null && snapshot.State == DeviceState.Ready)
        {
            _ = ReadEcidAsync(snapshot.Udid);
        }
    }

    private async Task ReadEcidAsync(string udid)
    {
        try
        {
            _ecid = (await _info.ReadChipIdentityAsync(udid).ConfigureAwait(true)).Ecid;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.IDeviceException)
        {
            // Without the ECID any DFU device counts; fine with one device attached.
        }
    }

    [RelayCommand(CanExecute = nameof(HasLayout))]
    private void Start()
    {
        _steps = DfuGuide.StepsFor(Layout);
        _attempt++;
        _disconnectedAt = null;
        _targetVisible = _devices.Devices.Any(IsTarget);
        ReleaseHint = null;
        _devices.DeviceChanged -= OnDeviceChanged;
        _devices.DeviceChanged += OnDeviceChanged;
        _clock.Restart();
        _stepStart = TimeSpan.Zero;
        Phase = DfuGuidePhase.GetReady;
        Instruction = Strings.DfuGetReady;
        StepCounter = string.Empty;
        IsTimed = true;
        SetButtons(DeviceButtons.None);
        _ticker.Start();
        Tick();
    }

    [RelayCommand]
    private void Cancel()
    {
        Stop();
        Phase = DfuGuidePhase.Setup;
        SetButtons(DeviceButtons.None);
    }

    [RelayCommand]
    private void Close()
    {
        Stop();
        IsOpen = false;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void Stop()
    {
        _ticker.Stop();
        _clock.Stop();
        _devices.DeviceChanged -= OnDeviceChanged;
    }

    private void Tick()
    {
        var now = _clock.Elapsed;
        if (Phase == DfuGuidePhase.GetReady)
        {
            var left = GetReadySeconds - now.TotalSeconds;
            if (left > 0)
            {
                SecondsText = Math.Ceiling(left).ToString(CultureInfo.CurrentCulture);
                StepPercent = 100 * (1 - (left / GetReadySeconds));
                return;
            }

            Phase = DfuGuidePhase.Running;
            _runStart = now;
            EnterStep(0, now);
        }

        if (Phase != DfuGuidePhase.Running)
        {
            return;
        }

        var step = _steps[StepIndex];
        var inStep = (now - _stepStart).TotalSeconds;

        // Volume up, volume down, then hold: show the two taps once at the start of the step.
        if (step.Id == DfuStepId.TapsThenHoldPower)
        {
            SetButtons(inStep < 0.7 ? DeviceButtons.VolumeUp : inStep < 1.4 ? DeviceButtons.VolumeDown : DeviceButtons.Power);
        }

        if (step.EndsOn == DfuStepEnd.Timer)
        {
            var left = Math.Max(0, step.Seconds - inStep);
            SecondsText = string.Format(CultureInfo.CurrentCulture, s_secondsFormat, Math.Ceiling(left));
            StepPercent = 100 * Math.Min(1, inStep / step.Seconds);
        }
        else
        {
            SecondsText = string.Format(CultureInfo.CurrentCulture, s_secondsFormat, Math.Floor(inStep));
        }

        // A visible device must restart before anything else makes sense; a device the app cannot see
        // (e.g. powered off) is guided by time.
        var limit = step.EndsOn == DfuStepEnd.Disconnect && !_targetVisible ? DfuGuide.UntilBlackBlindSeconds : step.Seconds;
        if (inStep < limit)
        {
            return;
        }

        switch (step.EndsOn)
        {
            case DfuStepEnd.Dfu:
                Fail(DfuFailure.NothingSeen);
                break;
            case DfuStepEnd.Disconnect when _targetVisible:
                Note(Strings.DfuDetailNoRestart, inStep);
                Fail(DfuFailure.NoRestart);
                break;
            default:
                EnterStep(StepIndex + 1, now);
                break;
        }
    }

    private void EnterStep(int index, TimeSpan now)
    {
        var step = _steps[index];
        StepIndex = index;
        _stepStart = now;
        StepCounter = string.Format(CultureInfo.CurrentCulture, s_stepFormat, index + 1, _steps.Count);
        Instruction = StepText(step);
        IsTimed = step.EndsOn == DfuStepEnd.Timer;
        StepPercent = 0;
        ReleaseHint = index > 0 && !step.Held.HasFlag(DeviceButtons.Power) ? ReleaseText() : null;
        SetButtons(step.Id == DfuStepId.TapsThenHoldPower ? DeviceButtons.VolumeUp : step.Held);
    }

    private void OnDeviceChanged(object? sender, DeviceChangedEventArgs e) => Dispatcher.UIThread.Post(() => Handle(e));

    private void Handle(DeviceChangedEventArgs e)
    {
        if (Phase is not (DfuGuidePhase.Running or DfuGuidePhase.GetReady))
        {
            return;
        }

        var device = e.Device;
        var seconds = (_clock.Elapsed - _stepStart).TotalSeconds;
        if (e.Kind == DeviceChangeKind.Removed)
        {
            if (IsTarget(device) && _disconnectedAt is null && Phase == DfuGuidePhase.Running)
            {
                _disconnectedAt = _clock.Elapsed;
                Note(Strings.DfuDetailRestart, seconds);
                if (_steps[StepIndex].EndsOn == DfuStepEnd.Disconnect)
                {
                    EnterStep(StepIndex + 1, _clock.Elapsed);
                }
            }

            return;
        }

        if (!IsTarget(device))
        {
            return;
        }

        // Learn the ECID from a Recovery/DFU entry so later attempts recognise the device by it.
        _ecid ??= device.Recovery?.Ecid;

        switch (device.State)
        {
            case DeviceState.Dfu:
                Note(Strings.DfuDetailDfu, SinceRestart());
                Succeed();
                break;
            case DeviceState.Recovery when _disconnectedAt is not null:
                Note(Strings.DfuDetailRecovery, SinceRestart());
                Fail(DfuFailure.Recovery);
                break;
            case DeviceState.Connecting or DeviceState.Ready or DeviceState.NotPaired or DeviceState.Locked or DeviceState.WaitingForTrust
                when _disconnectedAt is not null && e.Kind == DeviceChangeKind.Added:
                Note(Strings.DfuDetailBooted, SinceRestart());
                Fail(DfuFailure.Booted);
                break;
        }
    }

    /// <summary>
    /// The guided device in any mode. Its key changes between normal mode (UDID) and Recovery/DFU (ECID), so
    /// it is matched by ECID when known, otherwise by model (normal mode has no ECID in the snapshot).
    /// </summary>
    private bool IsTarget(DeviceSnapshot device)
    {
        if (device.Udid == _targetKey)
        {
            return true;
        }

        if (device.State == DeviceState.Restoring)
        {
            return false;
        }

        if (device.Recovery is { } recovery && _ecid is { } ecid)
        {
            return recovery.Ecid == ecid;
        }

        return _productType is null || device.ProductType is null || device.ProductType == _productType;
    }

    /// <summary>Restart time counted from the first instruction (not from the get-ready countdown).</summary>
    private double? RestartSeconds => _disconnectedAt is { } at ? (at - _runStart).TotalSeconds : null;

    private double SinceRestart() => _disconnectedAt is { } at ? (_clock.Elapsed - at).TotalSeconds : 0;

    private void Succeed()
    {
        Stop();
        ResultText = Strings.DfuSucceeded;
        Phase = DfuGuidePhase.Succeeded;
        LogResult(Layout, "DFU", RestartSeconds, _attempt);
    }

    private void Fail(DfuFailure failure)
    {
        Stop();
        ResultText = failure switch
        {
            DfuFailure.Recovery => Strings.DfuFailedRecovery,
            DfuFailure.Booted => Strings.DfuFailedBooted,
            DfuFailure.NoRestart => Layout is DfuLayout.SideButton or DfuLayout.TopButton
                ? Strings.DfuFailedNoRestartTaps
                : Format(Strings.DfuFailedNoRestart, PowerName, SecondName),
            _ => Strings.DfuFailedNothing,
        };
        Phase = DfuGuidePhase.Failed;
        SetButtons(DeviceButtons.None);
        var result = failure.ToString();
        LogResult(Layout, result, RestartSeconds, _attempt);
    }

    private void Note(string format, double seconds)
    {
        _details.Append(CultureInfo.CurrentCulture, $"{_attempt}: ")
            .AppendFormat(CultureInfo.CurrentCulture, format, seconds.ToString("0.0", CultureInfo.CurrentCulture))
            .AppendLine();
        DetailsText = _details.ToString().TrimEnd();
    }

    private void SetButtons(DeviceButtons buttons)
    {
        if (ActiveButtons == buttons)
        {
            return;
        }

        ActiveButtons = buttons;
        OnPropertyChanged(nameof(PowerActive));
        OnPropertyChanged(nameof(HomeActive));
        OnPropertyChanged(nameof(VolumeUpActive));
        OnPropertyChanged(nameof(VolumeDownActive));
    }

    private string PowerName => Layout switch
    {
        DfuLayout.TopButton => Strings.DfuButtonTop,
        DfuLayout.HomeButton => IsTablet ? Strings.DfuButtonTop : Strings.DfuButtonPower,
        _ => Strings.DfuButtonSide,
    };

    private string SecondName => Layout == DfuLayout.HomeButton ? Strings.DfuButtonHome : Strings.DfuButtonVolumeDown;

    private string StepText(DfuStep step) => step.Id switch
    {
        DfuStepId.HoldBoth => Format(Strings.DfuStepHoldBoth, PowerName, SecondName),
        DfuStepId.KeepSecond => Format(Strings.DfuStepKeepSecond, PowerName, SecondName),
        DfuStepId.TapsThenHoldPower => Layout == DfuLayout.TopButton
            ? Format(Strings.DfuStepTapsTablet, PowerName)
            : Format(Strings.DfuStepTaps, PowerName),
        DfuStepId.HoldPowerAndVolumeDown => Format(Strings.DfuStepHoldPowerVolume, PowerName, VolumeDownName),
        _ => Format(Strings.DfuStepKeepVolume, PowerName, VolumeDownName),
    };

    private string VolumeDownName => Layout == DfuLayout.TopButton ? Strings.DfuButtonVolumeFar : Strings.DfuButtonVolumeDown;

    private string ReleaseText() => Format(Strings.DfuReleaseNow, PowerName);

    /// <summary>Button names are lower case mid-sentence; a sentence may start with one.</summary>
    private static string Format(string format, params object[] args)
    {
        var text = string.Format(CultureInfo.CurrentCulture, format, args);
        return text.Length > 0 && char.IsLower(text[0]) ? char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..] : text;
    }

    public void Dispose()
    {
        Stop();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "DFU guide {Layout}: {Result} (restart {RestartSeconds:0.0} s into the first step, attempt {Attempt})")]
    private partial void LogResult(DfuLayout layout, string result, double? restartSeconds, int attempt);
}
