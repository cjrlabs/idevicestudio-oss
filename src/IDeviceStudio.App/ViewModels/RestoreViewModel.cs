using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Core.Firmware;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

public enum RestorePhase
{
    /// <summary>Choosing update/erase and confirming.</summary>
    Setup,
    Running,
    Succeeded,
    Failed,
}

/// <summary>
/// Installs one IPSW on one device. A device in normal mode is put into Recovery by the app first (it can
/// take minutes to show up there, longer than idevicerestore waits), then idevicerestore runs for its ECID.
/// The restore is not cancellable: stopping it midway leaves the device in Recovery.
/// </summary>
public sealed partial class RestoreViewModel : ViewModelBase
{
    private const int MaxLogLines = 300;
    private static readonly TimeSpan s_recoveryTimeout = TimeSpan.FromMinutes(5);

    private static readonly CompositeFormat s_targetFormat = CompositeFormat.Parse(Strings.RestoreTargetFormat);
    private static readonly CompositeFormat s_currentFormat = CompositeFormat.Parse(Strings.RestoreCurrentFormat);
    private static readonly CompositeFormat s_percentFormat = CompositeFormat.Parse(Strings.PercentFormat);
    private static readonly CompositeFormat s_stepFormat = CompositeFormat.Parse(Strings.RestoreStepFormat);
    private static readonly CompositeFormat s_elapsedFormat = CompositeFormat.Parse(Strings.RestoreElapsedFormat);
    private static readonly TimeSpan s_staleAfter = TimeSpan.FromSeconds(15);
    private static readonly CompositeFormat s_exitCodeFormat = CompositeFormat.Parse(Strings.RestoreExitCodeFormat);

    private readonly DeviceItemViewModel _device;
    private readonly IDeviceManager _devices;
    private readonly IDevicePowerService _power;
    private readonly IRestoreRunner _runner;
    private readonly ILogger _logger;
    private readonly Action _close;
    private readonly Queue<string> _log = new();
    private readonly Stopwatch _clock = new();
    private TimeSpan _lastProgressAt;
    private RestoreStage _rawStage;
    private DispatcherTimer? _ticker;

    public RestoreViewModel(
        DeviceItemViewModel device,
        FirmwareVersion firmware,
        string ipswPath,
        IDeviceManager devices,
        IDevicePowerService power,
        IRestoreRunner runner,
        ILogger logger,
        Action close)
    {
        _device = device;
        Firmware = firmware;
        IpswPath = ipswPath;
        _devices = devices;
        _power = power;
        _runner = runner;
        _logger = logger;
        _close = close;
        CanUpdate = !IsDowngrade(device.Snapshot.ProductVersion, firmware.Version);
        Erase = !CanUpdate;
        FindMy = device.Details?.FindMy ?? FindMyStatus.Unknown;
    }

    public FirmwareVersion Firmware { get; }

    public string IpswPath { get; }

    public string DeviceTitle => _device.Title;

    public string TargetText => string.Format(CultureInfo.CurrentCulture, s_targetFormat, Firmware.Version, Firmware.BuildId);

    public string? CurrentText => _device.Snapshot.ProductVersion is { } version
        ? string.Format(CultureInfo.CurrentCulture, s_currentFormat, version)
        : null;

    public bool HasCurrentText => CurrentText is not null;

    /// <summary>Update keeps data but cannot go to an older version.</summary>
    public bool CanUpdate { get; }

    public bool ShowDowngradeHint => !CanUpdate;

    public FindMyStatus FindMy { get; }

    public string FindMyText => FindMy switch
    {
        FindMyStatus.On => Strings.RestoreFindMyOn,
        FindMyStatus.Off => Strings.RestoreFindMyOff,
        _ => Strings.RestoreFindMyUnknown,
    };

    public bool FindMyIsOn => FindMy == FindMyStatus.On;

    public bool FindMyIsOff => FindMy == FindMyStatus.Off;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeepData), nameof(CanStart), nameof(StartText))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool Erase { get; set; }

    /// <summary>Radio button partner of <see cref="Erase"/>.</summary>
    public bool KeepData
    {
        get => !Erase;
        set => Erase = !value;
    }

    /// <summary>Required for an erase: "I understand that all data will be erased."</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial bool EraseConfirmed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSetup), nameof(IsRunning), nameof(IsSucceeded), nameof(IsFailed), nameof(CanStart), nameof(CanClose))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(CloseCommand))]
    public partial RestorePhase Phase { get; private set; }

    public bool IsSetup => Phase == RestorePhase.Setup;

    public bool IsRunning => Phase == RestorePhase.Running;

    public bool IsSucceeded => Phase == RestorePhase.Succeeded;

    public bool IsFailed => Phase == RestorePhase.Failed;

    public bool CanClose => Phase != RestorePhase.Running;

    public bool CanStart => Phase == RestorePhase.Setup && (!Erase || EraseConfirmed);

    public string StartText => Erase ? Strings.RestoreStartErase : Strings.RestoreStartUpdate;

    public string SucceededText => Erase ? Strings.RestoreSucceededErase : Strings.RestoreSucceededUpdate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StageText), nameof(StepText))]
    public partial RestoreStage Stage { get; private set; }

    /// <summary>0–100 within the current stage.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    public partial double Percent { get; private set; }

    /// <summary>
    /// Pulsing bar, no number: for stages without dense progress (preparing, firmware) and whenever no value
    /// came for a while. A number that stands still for minutes looks like a hang.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPercent))]
    public partial bool IsIndeterminate { get; private set; } = true;

    public bool ShowPercent => !IsIndeterminate;

    [ObservableProperty]
    public partial string? ElapsedText { get; private set; }

    /// <summary>"Step 2 of 4". Recovery and starting count as step 1.</summary>
    public string StepText => string.Format(CultureInfo.CurrentCulture, s_stepFormat, Stage switch
    {
        RestoreStage.CopyingSystem => 2,
        RestoreStage.VerifyingSystem => 3,
        RestoreStage.UpdatingFirmware => 4,
        _ => 1,
    });

    public string StageText => Stage switch
    {
        RestoreStage.Preparing => Strings.RestoreStagePreparing,
        RestoreStage.EnteringRecovery => Strings.RestoreStageEnteringRecovery,
        RestoreStage.StartingRestore => Strings.RestoreStageStarting,
        RestoreStage.CopyingSystem => Strings.RestoreStageCopying,
        RestoreStage.VerifyingSystem => Strings.RestoreStageVerifying,
        _ => Strings.RestoreStageFirmware,
    };

    public string PercentText => string.Format(CultureInfo.CurrentCulture, s_percentFormat, (int)Percent);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLog))]
    public partial string LogText { get; private set; } = string.Empty;

    public bool HasLog => LogText.Length > 0;

    [ObservableProperty]
    public partial UserError? Error { get; private set; }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        Phase = RestorePhase.Running;
        Error = null;
        _log.Clear();
        LogText = string.Empty;
        Percent = 0;
        IsIndeterminate = true;
        Stage = RestoreStage.Preparing;
        _rawStage = RestoreStage.Preparing;
        _clock.Restart();
        _ticker = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick());
        _ticker.Start();
        Tick();
        LogStarted(Firmware.ProductType, Firmware.BuildId, Erase);
        try
        {
            var ecid = await ReachRecoveryAsync().ConfigureAwait(true);
            if (ecid is null)
            {
                return;
            }

            Stage = RestoreStage.StartingRestore;
            var progress = new Progress<RestoreProgress>(OnProgress);

            // No cancellation: closing the app leaves idevicerestore running on its own until it is done.
            var result = await _runner.RunAsync(new RestoreRequest(ecid.Value, IpswPath, Erase), progress, line => Dispatcher.UIThread.Post(() => AddLog(line)), CancellationToken.None).ConfigureAwait(true);
            if (result.Succeeded)
            {
                Phase = RestorePhase.Succeeded;
                LogFinished(Firmware.BuildId, _clock.Elapsed.TotalSeconds);
            }
            else
            {
                Fail(Strings.RestoreFailed, result.Error ?? string.Format(CultureInfo.CurrentCulture, s_exitCodeFormat, result.ExitCode));
                LogFailed(Firmware.BuildId, result.ExitCode, string.Join(Environment.NewLine, _log.TakeLast(30)));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception
            or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.IDeviceException)
        {
            Phase = RestorePhase.Failed;
            Error = UserError.From(Strings.RestoreFailed, ex);
            LogException(Firmware.BuildId, ex);
        }
        finally
        {
            _ticker?.Stop();
            _ticker = null;
            _clock.Stop();
        }
    }

    /// <summary>
    /// idevicerestore's steps interleave: on newer devices small firmware uploads come before and between the
    /// system copies (iPhone 14 Pro: firmware, copy, firmware, copy …). The shown step never goes back, and
    /// firmware values before the check only make the bar pulse until the copy reports again.
    /// </summary>
    private void OnProgress(RestoreProgress p)
    {
        if (p.Stage != _rawStage)
        {
            LogStage(p.Stage, _clock.Elapsed.TotalSeconds);
            _rawStage = p.Stage;
        }

        var shown = p.Stage == RestoreStage.UpdatingFirmware && Stage < RestoreStage.VerifyingSystem ? Stage : p.Stage;
        if (shown < Stage || (p.Stage == RestoreStage.UpdatingFirmware && shown != p.Stage))
        {
            // A value of another step: keep the shown step, let the bar pulse.
            _lastProgressAt = _clock.Elapsed - s_staleAfter - TimeSpan.FromSeconds(1);
            Tick();
            return;
        }

        Stage = shown;
        Percent = 100 * p.Fraction;
        _lastProgressAt = _clock.Elapsed;
        Tick();
    }

    /// <summary>Every second while running: elapsed time, and the bar falls back to pulsing when values stop.</summary>
    private void Tick()
    {
        var elapsed = _clock.Elapsed;
        ElapsedText = string.Format(CultureInfo.CurrentCulture, s_elapsedFormat, elapsed.ToString(elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture));
        IsIndeterminate = Stage is not (RestoreStage.CopyingSystem or RestoreStage.VerifyingSystem)
            || elapsed - _lastProgressAt > s_staleAfter;
    }

    /// <summary>The ECID of the device in Recovery/DFU; puts a device in normal mode there first.</summary>
    private async Task<ulong?> ReachRecoveryAsync()
    {
        if (_device.Snapshot.Recovery is { } recovery)
        {
            return recovery.Ecid;
        }

        Stage = RestoreStage.EnteringRecovery;
        AddLog(Strings.RestoreLogEnteringRecovery);
        var ecid = await _power.EnterRecoveryAsync(_device.Udid).ConfigureAwait(true);
        if (ecid is null)
        {
            Fail(Strings.RestoreNoEcid, null);
            return null;
        }

        if (await WaitForRecoveryAsync(ecid.Value).ConfigureAwait(true))
        {
            AddLog(Strings.RestoreLogInRecovery);
            return ecid;
        }

        Fail(Strings.RestoreRecoveryTimeout, null);
        return null;
    }

    private async Task<bool> WaitForRecoveryAsync(ulong ecid)
    {
        var appeared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check()
        {
            if (_devices.Devices.Any(d => d.Recovery?.Ecid == ecid))
            {
                appeared.TrySetResult();
            }
        }

        void OnChanged(object? sender, DeviceChangedEventArgs e) => Check();

        _devices.DeviceChanged += OnChanged;
        try
        {
            Check();
            await appeared.Task.WaitAsync(s_recoveryTimeout).ConfigureAwait(true);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            _devices.DeviceChanged -= OnChanged;
        }
    }

    private void Fail(string message, string? details)
    {
        Phase = RestorePhase.Failed;
        Error = new UserError(message, Strings.RestoreFailedHint, details);
    }

    private void AddLog(string line)
    {
        _log.Enqueue(line);
        while (_log.Count > MaxLogLines)
        {
            _log.Dequeue();
        }

        LogText = string.Join(Environment.NewLine, _log);
    }

    [RelayCommand(CanExecute = nameof(CanClose))]
    private void Close() => _close();

    internal static bool IsDowngrade(string? current, string target)
        => current is not null && Version.TryParse(Pad(current), out var from) && Version.TryParse(Pad(target), out var to) && to < from;

    private static string Pad(string version) => version.Contains('.', StringComparison.Ordinal) ? version : version + ".0";

    [LoggerMessage(Level = LogLevel.Information, Message = "Restore {ProductType} {BuildId} started, erase: {Erase}")]
    private partial void LogStarted(string productType, string buildId, bool erase);

    [LoggerMessage(Level = LogLevel.Information, Message = "Restore stage {Stage} at {Seconds:0} s")]
    private partial void LogStage(RestoreStage stage, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Restore {BuildId} finished after {Seconds:0} s")]
    private partial void LogFinished(string buildId, double seconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Restore {BuildId} failed with exit code {ExitCode}. Last output (redacted):\n{Output}")]
    private partial void LogFailed(string buildId, int exitCode, string output);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Restore {BuildId} failed")]
    private partial void LogException(string buildId, Exception ex);
}
