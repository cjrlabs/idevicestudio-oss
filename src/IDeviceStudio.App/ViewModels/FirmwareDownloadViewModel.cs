using System.Diagnostics;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Firmware;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

/// <summary>
/// Download state of one IPSW. Owned by the firmware page and shared by every row that shows the
/// same file, so a running download survives switching models.
/// </summary>
public sealed partial class FirmwareDownloadViewModel : ViewModelBase, IDisposable
{
    private static readonly CompositeFormat s_progressFormat = CompositeFormat.Parse(Strings.FirmwareProgressFormat);
    private static readonly CompositeFormat s_minutesLeftFormat = CompositeFormat.Parse(Strings.FirmwareMinutesLeftFormat);
    private static readonly CompositeFormat s_verifyingFormat = CompositeFormat.Parse(Strings.FirmwareVerifyingFormat);
    private static readonly CompositeFormat s_partialFormat = CompositeFormat.Parse(Strings.FirmwarePartialFormat);

    private readonly IFirmwareStore _store;
    private readonly ILogger _logger;
    private CancellationTokenSource? _cts;
    private Stopwatch? _clock;
    private double _bytesPerSecond;

    public FirmwareDownloadViewModel(FirmwareVersion firmware, IFirmwareStore store, ILogger logger)
    {
        Firmware = firmware;
        _store = store;
        _logger = logger;
        Refresh();
    }

    public FirmwareVersion Firmware { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloaded), nameof(CanStart), nameof(StartText), nameof(HasPartial), nameof(PartialText))]
    public partial string? FilePath { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartText), nameof(HasPartial), nameof(PartialText))]
    public partial long PartialBytes { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStart), nameof(HasPartial))]
    public partial bool IsRunning { get; private set; }

    [ObservableProperty]
    public partial bool IsVerifying { get; private set; }

    /// <summary>0–100.</summary>
    [ObservableProperty]
    public partial double Percent { get; private set; }

    [ObservableProperty]
    public partial string? ProgressText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool IsDownloaded => FilePath is not null;

    public bool CanStart => !IsRunning && !IsDownloaded;

    public bool HasPartial => !IsRunning && !IsDownloaded && PartialBytes > 0;

    public string PartialText => string.Format(CultureInfo.CurrentCulture, s_partialFormat, FormatBytes(PartialBytes), FormatBytes(Firmware.Size));

    public string StartText => PartialBytes > 0 ? Strings.FirmwareResume : Strings.FirmwareDownload;

    /// <summary>Re-reads the disk (after a folder change or a delete elsewhere). Ignored while running.</summary>
    public void Refresh()
    {
        if (IsRunning)
        {
            return;
        }

        try
        {
            var state = _store.GetState(Firmware);
            FilePath = state.Path;
            PartialBytes = state.PartialBytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            FilePath = null;
            PartialBytes = 0;
        }
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        if (!CanStart)
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        _cts = cts;
        Error = null;
        IsRunning = true;
        IsVerifying = false;
        Percent = 0;
        ProgressText = null;
        _clock = Stopwatch.StartNew();
        _bytesPerSecond = 0;
        var progress = new Progress<DownloadProgress>(OnProgress);
        LogStarted(Firmware.BuildId, Firmware.ProductType, PartialBytes);
        try
        {
            FilePath = await _store.DownloadAsync(Firmware, progress, cts.Token).ConfigureAwait(true);
            LogFinished(Firmware.BuildId, _clock.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            LogCancelled(Firmware.BuildId);
        }
        catch (FirmwareIntegrityException ex)
        {
            Error = new UserError(Strings.FirmwareDownloadCorrupt, null, ex.Message);
            LogFailed(Firmware.BuildId, ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TimeoutException or TaskCanceledException)
        {
            Error = UserError.From(Strings.FirmwareDownloadFailed, ex);
            LogFailed(Firmware.BuildId, ex);
        }
        finally
        {
            _cts = null;
            IsRunning = false;
            IsVerifying = false;
            ProgressText = null;
            Refresh();
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void ShowInFolder()
    {
        if (FilePath is null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", ["/select,", FilePath]))?.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            LogShowFailed(ex);
        }
    }

    [RelayCommand]
    private void Delete()
    {
        if (IsRunning)
        {
            return;
        }

        try
        {
            _store.Delete(Firmware);
            Error = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = UserError.From(Strings.FirmwareDeleteFailed, ex);
        }

        Refresh();
    }

    private void OnProgress(DownloadProgress p)
    {
        if (!IsRunning)
        {
            return;
        }

        Percent = p.Total > 0 ? Math.Clamp(100.0 * p.Done / p.Total, 0, 100) : 0;
        if (p.Phase == DownloadPhase.Verifying)
        {
            IsVerifying = true;
            ProgressText = string.Format(CultureInfo.CurrentCulture, s_verifyingFormat, Percent);
            return;
        }

        // Smoothed over the whole run; bytes resumed from disk don't count as speed.
        var seconds = _clock?.Elapsed.TotalSeconds ?? 0;
        if (seconds > 1)
        {
            _bytesPerSecond = (p.Done - p.Resumed) / seconds;
        }

        var text = string.Format(CultureInfo.CurrentCulture, s_progressFormat, FormatBytes(p.Done), FormatBytes(p.Total), FormatBytes((long)_bytesPerSecond));
        if (_bytesPerSecond > 0 && p.Total > p.Done && seconds > 3)
        {
            var minutes = Math.Max(1, (int)Math.Ceiling((p.Total - p.Done) / _bytesPerSecond / 60));
            text += " · " + string.Format(CultureInfo.CurrentCulture, s_minutesLeftFormat, minutes);
        }

        ProgressText = text;
    }

    internal static string FormatBytes(long bytes) => bytes >= 1_000_000_000
        ? (bytes / 1_000_000_000.0).ToString("0.0", CultureInfo.CurrentCulture) + " GB"
        : (bytes / 1_000_000.0).ToString("0", CultureInfo.CurrentCulture) + " MB";

    public void Dispose() => _cts?.Cancel();

    [LoggerMessage(Level = LogLevel.Information, Message = "IPSW download {BuildId} ({ProductType}) started, {Resumed} bytes already there")]
    private partial void LogStarted(string buildId, string productType, long resumed);

    [LoggerMessage(Level = LogLevel.Information, Message = "IPSW download {BuildId} verified after {Seconds:0} s")]
    private partial void LogFinished(string buildId, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "IPSW download {BuildId} cancelled")]
    private partial void LogCancelled(string buildId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "IPSW download {BuildId} failed")]
    private partial void LogFailed(string buildId, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Showing the IPSW in Explorer failed")]
    private partial void LogShowFailed(Exception ex);
}
