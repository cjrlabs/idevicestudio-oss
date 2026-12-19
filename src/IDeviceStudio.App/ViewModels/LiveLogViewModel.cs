using System.ComponentModel;
using System.Globalization;
using System.Text;
using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Diagnostics;
using Microsoft.Extensions.Logging;

using IDeviceStudio.App.Settings;

namespace IDeviceStudio.App.ViewModels;

public enum LiveLogStatus
{
    Stopped,
    Connecting,
    Running,
    Interrupted,
}

/// <summary>
/// Live device log of the selected device. Runs while the Live-Log section is visible and the
/// device is ready; reconnects by itself after a restart. Log content is never written to our log.
/// </summary>
public sealed partial class LiveLogViewModel : ViewModelBase, IDisposable
{
    /// <summary>Everything received (filter and export work on this).</summary>
    internal const int MaxBuffer = 50_000;

    /// <summary>Rows in the list; more makes scrolling and filtering sluggish without helping anyone.</summary>
    internal const int MaxVisible = 5_000;

    private static readonly CompositeFormat s_runningFormat = CompositeFormat.Parse(Strings.LogStatusRunningFormat);
    private static readonly CompositeFormat s_pausedFormat = CompositeFormat.Parse(Strings.LogStatusPausedFormat);
    private static readonly CompositeFormat s_exportedFormat = CompositeFormat.Parse(Strings.LogExportedFormat);

    private readonly ISyslogService _syslog;
    private readonly ILogger _logger;
    private readonly DevicesViewModel _devices;
    private readonly List<SyslogEntry> _buffer = [];
    /// <summary>Measured: removal arrives ~1.4 s after the stream breaks (iPhone 8, iOS 16).</summary>
    private static readonly TimeSpan UnplugGrace = TimeSpan.FromSeconds(3);

    private DeviceItemViewModel? _device;
    private string? _bufferUdid;
    private bool _active;
    private CancellationTokenSource? _cts;

    public LiveLogViewModel(DevicesViewModel devices, ISyslogService syslog, AppSettings settings, ILogger logger)
    {
        Settings = settings;
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.ExpertMode) && MinimumLevel is not null)
            {
                Rebuild();
            }
        };
        _devices = devices;
        _syslog = syslog;
        _logger = logger;
        _devices.PropertyChanged += OnDevicesChanged;
        Attach(_devices.Selected);
    }

    /// <summary>Expert mode adds the PID and library to each row.</summary>
    public AppSettings Settings { get; }

    public AvaloniaList<SyslogEntry> Visible { get; } = [];

    /// <summary>Raised after rows were appended (the view scrolls to the end).</summary>
    public event EventHandler? EntriesAppended;

    /// <summary>Set by the view: asks for a target file, returns its local path.</summary>
    public Func<Task<string?>>? PickSaveFile { get; set; }

    [ObservableProperty]
    public partial string? FilterText { get; set; }

    [ObservableProperty]
    public partial bool OnlyErrors { get; set; }

    /// <summary>Expert mode: minimum level choices, from "all" to "faults and worse".</summary>
    public IReadOnlyList<LogLevelOption> LevelOptions { get; } =
    [
        new(SyslogLevel.Unknown, Strings.LogLevelAll),
        new(SyslogLevel.Notice, Strings.LogLevelNotice),
        new(SyslogLevel.Warning, Strings.LogLevelWarning),
        new(SyslogLevel.Error, Strings.LogLevelError),
        new(SyslogLevel.Fault, Strings.LogLevelFault),
    ];

    /// <summary>Only applied in expert mode; the "only errors" box works on top of it.</summary>
    [ObservableProperty]
    public partial LogLevelOption? MinimumLevel { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseText), nameof(StatusText))]
    public partial bool IsPaused { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsInterrupted), nameof(IsWaiting))]
    public partial LiveLogStatus Status { get; private set; }

    [ObservableProperty]
    public partial UserError? Error { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    [ObservableProperty]
    public partial UserError? ExportError { get; private set; }

    public bool IsInterrupted => Status == LiveLogStatus.Interrupted;

    public bool IsWaiting => Status == LiveLogStatus.Connecting && _buffer.Count == 0;

    public bool HasEntries => _buffer.Count > 0;

    public bool ShowNoMatches => _buffer.Count > 0 && Visible.Count == 0;

    public string PauseText => IsPaused ? Strings.LogResume : Strings.LogPause;

    public string StatusText => Status switch
    {
        LiveLogStatus.Connecting when _buffer.Count == 0 => Strings.LogStatusConnecting,
        LiveLogStatus.Interrupted => Strings.LogInterrupted,
        _ when IsPaused => string.Format(CultureInfo.CurrentCulture, s_pausedFormat, _buffer.Count),
        _ => string.Format(CultureInfo.CurrentCulture, s_runningFormat, _buffer.Count, Visible.Count),
    };

    /// <summary>Called by the page: true while the Live-Log section is on screen.</summary>
    public void SetActive(bool active)
    {
        _active = active;
        UpdateRunning();
    }

    public void Dispose()
    {
        _devices.PropertyChanged -= OnDevicesChanged;
        Attach(null);
        Stop();
    }

    [RelayCommand]
    private void TogglePause()
    {
        IsPaused = !IsPaused;
        if (!IsPaused)
        {
            Rebuild();
        }
    }

    [RelayCommand]
    private void Clear()
    {
        _buffer.Clear();
        Visible.Clear();
        Message = null;
        RaiseCounts();
    }

    [RelayCommand]
    private void Reconnect()
    {
        Stop();
        Error = null;
        UpdateRunning();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ExportAsync()
    {
        if (PickSaveFile is null || _buffer.Count == 0)
        {
            return;
        }

        ExportError = null;
        var path = await PickSaveFile().ConfigureAwait(true);
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        // Snapshot on the UI thread; the buffer keeps changing while we write.
        var lines = _buffer.Where(Matches).Select(e => e.Raw).ToList();
        try
        {
            await Task.Run(() => File.WriteAllLines(path, lines, new UTF8Encoding(false))).ConfigureAwait(true);
            Message = string.Format(CultureInfo.CurrentCulture, s_exportedFormat, lines.Count, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Exporting the device log failed");
            Message = null;
            ExportError = UserError.From(Strings.LogExportFailed, ex);
        }
    }

    /// <summary>Raw lines of the given rows, for the clipboard.</summary>
    public static string ToText(IEnumerable<SyslogEntry> entries) => string.Join(Environment.NewLine, entries.Select(e => e.Raw));

    partial void OnFilterTextChanged(string? value) => Rebuild();

    partial void OnOnlyErrorsChanged(bool value) => Rebuild();

    partial void OnMinimumLevelChanged(LogLevelOption? value) => Rebuild();

    private void OnDevicesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevicesViewModel.Selected))
        {
            Attach(_devices.Selected);
        }
    }

    private void Attach(DeviceItemViewModel? device)
    {
        if (_device == device)
        {
            return;
        }

        if (_device is not null)
        {
            _device.PropertyChanged -= OnDeviceChanged;
        }

        Stop();
        _device = device;
        if (_device is not null)
        {
            _device.PropertyChanged += OnDeviceChanged;
        }

        // Another device: its log has nothing to do with the old one.
        if (_device?.Udid != _bufferUdid)
        {
            Clear();
            _bufferUdid = _device?.Udid;
        }

        Error = null;
        UpdateRunning();
    }

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(DeviceItemViewModel.IsOk))
        {
            if (_device is { IsOk: true } && Status == LiveLogStatus.Interrupted)
            {
                // Back after a restart or re-plug: pick up again.
                Error = null;
                Status = LiveLogStatus.Stopped;
            }

            UpdateRunning();
        }
    }

    private void UpdateRunning()
    {
        var shouldRun = _active && _device is { IsOk: true };
        if (!shouldRun)
        {
            if (_cts is not null)
            {
                Stop();
            }

            return;
        }

        if (_cts is null && Status != LiveLogStatus.Interrupted)
        {
            _cts = new CancellationTokenSource();
            _ = RunAsync(_device!.Udid, _cts);
        }
    }

    private void Stop()
    {
        if (_cts is null)
        {
            return;
        }

        _cts.Cancel();
        _cts.Dispose();
        _cts = null;
        if (Status != LiveLogStatus.Interrupted)
        {
            Status = LiveLogStatus.Stopped;
        }
    }

    private async Task RunAsync(string udid, CancellationTokenSource cts)
    {
        var token = cts.Token;
        Status = LiveLogStatus.Connecting;
        var received = false;
        try
        {
            await foreach (var batch in _syslog.StreamAsync(udid, token).ConfigureAwait(true))
            {
                if (token.IsCancellationRequested)
                {
                    break;
                }

                Status = LiveLogStatus.Running;
                received = true;
                Append(batch);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                LogStreamEnded(_logger, ex.Message);

                // Unplugging breaks the stream ~1.5 s before Windows reports the device as removed. Give the
                // removal a moment to arrive (it cancels the token), so we show "no device" instead of a
                // misleading "didn't respond" error.
                try
                {
                    await Task.Delay(UnplugGrace, token).ConfigureAwait(true);
                }
                catch (OperationCanceledException)
                {
                }

                if (!token.IsCancellationRequested)
                {
                    Error = UserError.From(received ? Strings.LogInterrupted : Strings.LogStartFailed, ex);
                    Status = LiveLogStatus.Interrupted;
                }
            }
        }
        finally
        {
            if (_cts == cts)
            {
                _cts.Dispose();
                _cts = null;
            }
        }
    }

    private void Append(IReadOnlyList<SyslogEntry> batch)
    {
        _buffer.AddRange(batch);
        if (_buffer.Count > MaxBuffer)
        {
            _buffer.RemoveRange(0, _buffer.Count - MaxBuffer);
        }

        if (!IsPaused)
        {
            var matching = batch.Where(Matches).ToList();
            if (matching.Count > 0)
            {
                Visible.AddRange(matching);
                if (Visible.Count > MaxVisible)
                {
                    Visible.RemoveRange(0, Visible.Count - MaxVisible);
                }

                EntriesAppended?.Invoke(this, EventArgs.Empty);
            }
        }

        RaiseCounts();
    }

    private void Rebuild()
    {
        if (IsPaused)
        {
            return;
        }

        // Newest matches, up to MaxVisible, in time order.
        var rows = new List<SyslogEntry>(Math.Min(MaxVisible, _buffer.Count));
        for (var i = _buffer.Count - 1; i >= 0 && rows.Count < MaxVisible; i--)
        {
            if (Matches(_buffer[i]))
            {
                rows.Add(_buffer[i]);
            }
        }

        rows.Reverse();
        Visible.Clear();
        Visible.AddRange(rows);
        EntriesAppended?.Invoke(this, EventArgs.Empty);
        RaiseCounts();
    }

    private bool Matches(SyslogEntry entry)
    {
        if (OnlyErrors && !entry.IsError)
        {
            return false;
        }

        // Lines without a parsable level stay visible: hiding them would hide continuation text.
        if (Settings.ExpertMode && MinimumLevel is { Level: > SyslogLevel.Unknown } minimum
            && entry.Level != SyslogLevel.Unknown && entry.Level < minimum.Level)
        {
            return false;
        }

        var filter = FilterText?.Trim();
        return string.IsNullOrEmpty(filter) || entry.Matches(filter);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Device log stream ended: {Reason}")]
    private static partial void LogStreamEnded(ILogger logger, string reason);

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasEntries));
        OnPropertyChanged(nameof(ShowNoMatches));
        OnPropertyChanged(nameof(IsWaiting));
    }
}

/// <summary>One entry of the expert minimum-level filter.</summary>
public sealed record LogLevelOption(SyslogLevel Level, string Label)
{
    public override string ToString() => Label;
}
