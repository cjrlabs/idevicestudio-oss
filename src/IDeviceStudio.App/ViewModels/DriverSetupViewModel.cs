using System.Diagnostics;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Elevation;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Net;
using IDeviceStudio.Devices.Drivers;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

public enum DriverSetupState
{
    Checking,
    Ready,

    /// <summary>Apple Mobile Device Support is not installed.</summary>
    Missing,

    /// <summary>Installed, but the service is stopped, disabled or doesn't answer.</summary>
    ServiceProblem,

    /// <summary>Installing or repairing; see <see cref="DriverSetupViewModel.StepText"/>.</summary>
    Working,

    RebootRequired,
    Failed,
}

/// <summary>
/// First-run check for Apple Mobile Device Support. Shown over the pages only while something is
/// missing; installs Apple's own MSI from Apple's catalog after checking size and signature.
/// </summary>
public sealed partial class DriverSetupViewModel : ViewModelBase
{
    private static readonly CompositeFormat s_downloadFormat = CompositeFormat.Parse(Strings.DriverStepDownloadFormat);
    private static readonly CompositeFormat s_failedCodeFormat = CompositeFormat.Parse(Strings.DriverFailedCodeFormat);
    private static readonly CompositeFormat s_readyVersionFormat = CompositeFormat.Parse(Strings.DriverReadyVersionFormat);

    private static readonly HttpClient s_http = CreateHttpClient();

    /// <summary>Apple Devices in the Microsoft Store: Apple's own fallback when our install fails.</summary>
    private static readonly Uri s_storeApp = new("ms-windows-store://pdp/?productid=9NP83LWLPZ9K");

    private readonly ILogger<DriverSetupViewModel> _logger;

    public DriverSetupViewModel(ILogger<DriverSetupViewModel> logger)
    {
        _logger = logger;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVisible), nameof(IsChecking), nameof(IsMissing), nameof(IsServiceProblem), nameof(IsWorking),
        nameof(IsRebootRequired), nameof(IsFailed), nameof(CanDismiss), nameof(Title), nameof(Text), nameof(StatusText), nameof(IsReady))]
    public partial DriverSetupState State { get; private set; }

    /// <summary>"Later": hides the overlay for this session; Settings can bring it back.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVisible))]
    public partial bool IsDismissed { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServiceText), nameof(ServiceIsRunning), nameof(StartTypeText), nameof(AmdsVersionText), nameof(MuxText), nameof(ProductsText), nameof(HasProducts))]
    public partial AppleDriverStatus? Status { get; private set; }

    [ObservableProperty]
    public partial string? StepText { get; private set; }

    /// <summary>0..1 while downloading, null for steps without a known length.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProgressIndeterminate), nameof(ProgressPercent))]
    public partial double? Progress { get; private set; }

    /// <summary>A short line under the main text: cancelled, another install running, error code.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    /// <summary>msiexec log of the last failed install, offered for support.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLog))]
    public partial string? LogPath { get; private set; }

    /// <summary>Why the last install or repair failed (shared error template).</summary>
    [ObservableProperty]
    public partial UserError? Error { get; private set; }

    // ---- Details for the Tools page ("Apple drivers & services") ----

    public bool ServiceIsRunning => Status?.Service == ServiceState.Running;

    public string ServiceText => Status?.Service switch
    {
        null => "–",
        ServiceState.Running => Strings.DriverServiceRunning,
        ServiceState.Stopped => Strings.DriverServiceStopped,
        ServiceState.NotInstalled => Strings.DriverServiceNotInstalled,
        ServiceState.StartPending or ServiceState.ContinuePending => Strings.DriverServiceStarting,
        ServiceState.StopPending or ServiceState.PausePending or ServiceState.Paused => Strings.DriverServiceStopping,
        _ => Strings.DriverServiceUnknown,
    };

    public string StartTypeText => Status?.StartType switch
    {
        ServiceStartType.Automatic => Strings.DriverStartAutomatic,
        ServiceStartType.Manual => Strings.DriverStartManual,
        ServiceStartType.Disabled => Strings.DriverStartDisabled,
        _ => "–",
    };

    public string AmdsVersionText => Status?.AmdsVersion ?? Strings.DriverNotInstalledShort;

    public string MuxText => Status?.UsbmuxdReachable == true ? Strings.DriverMuxReachable : Strings.DriverMuxUnreachable;

    public string ProductsText => Status is { InstalledProducts.Count: > 0 } status ? string.Join("\n", status.InstalledProducts) : string.Empty;

    public bool HasProducts => Status is { InstalledProducts.Count: > 0 };

    public bool IsVisible => State != DriverSetupState.Ready && !IsDismissed;

    public bool IsReady => State == DriverSetupState.Ready;

    public bool IsChecking => State == DriverSetupState.Checking;

    public bool IsMissing => State == DriverSetupState.Missing;

    public bool IsServiceProblem => State == DriverSetupState.ServiceProblem;

    public bool IsWorking => State == DriverSetupState.Working;

    public bool IsRebootRequired => State == DriverSetupState.RebootRequired;

    public bool IsFailed => State == DriverSetupState.Failed;

    public bool CanDismiss => State is not (DriverSetupState.Working or DriverSetupState.Checking);

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    public bool HasLog => LogPath is not null && File.Exists(LogPath);

    public bool IsProgressIndeterminate => Progress is null;

    public double ProgressPercent => (Progress ?? 0) * 100;

    public string Title => State switch
    {
        DriverSetupState.Checking => Strings.DriverCheckingTitle,
        DriverSetupState.Missing => Strings.DriverMissingTitle,
        DriverSetupState.ServiceProblem => Strings.DriverServiceTitle,
        DriverSetupState.Working => Strings.DriverWorkingTitle,
        DriverSetupState.RebootRequired => Strings.DriverRebootTitle,
        DriverSetupState.Failed => Strings.DriverFailedTitle,
        _ => Strings.DriverReadyTitle,
    };

    public string Text => State switch
    {
        DriverSetupState.Checking => string.Empty,
        DriverSetupState.Missing => Strings.DriverMissingText,
        DriverSetupState.ServiceProblem => Strings.DriverServiceText,
        DriverSetupState.Working => Strings.DriverWorkingText,
        DriverSetupState.RebootRequired => Strings.DriverRebootText,
        DriverSetupState.Failed => Strings.DriverFailedText,
        _ => string.Empty,
    };

    /// <summary>One line for the settings page.</summary>
    public string StatusText => State switch
    {
        DriverSetupState.Ready when Status?.AmdsVersion is { } version => string.Format(CultureInfo.CurrentCulture, s_readyVersionFormat, version),
        DriverSetupState.Ready => Strings.DriverReadyTitle,
        _ => Title,
    };

    /// <summary>Checks at start; also used by "Check again" and the settings page.</summary>
    [RelayCommand]
    public async Task CheckAsync()
    {
        if (State == DriverSetupState.Working)
        {
            return;
        }

        State = DriverSetupState.Checking;
        Message = null;
        State = await QueryStateAsync().ConfigureAwait(true);
    }

    /// <summary>Settings → "Set up": shows the overlay again and checks.</summary>
    [RelayCommand]
    private async Task ShowAsync()
    {
        IsDismissed = false;
        await CheckAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void Dismiss() => IsDismissed = true;

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (State == DriverSetupState.Working)
        {
            return;
        }

        // No cancel button: msiexec must not be interrupted half way, and the download is short.
        var token = CancellationToken.None;
        State = DriverSetupState.Working;
        Message = null;
        Error = null;
        LogPath = null;
        string? msiPath = null;
        try
        {
            StepText = Strings.DriverStepResolve;
            Progress = null;
            var package = await AppleDriverCatalog.ResolveLatestAsync(s_http, token).ConfigureAwait(true);
            LogInstalling(package.ProductId, package.Size);

            var megabytes = package.Size / 1_000_000d;
            StepText = string.Format(CultureInfo.CurrentCulture, s_downloadFormat, 0d, megabytes);
            Progress = 0;
            var progress = new Progress<double>(p =>
            {
                Progress = p;
                StepText = string.Format(CultureInfo.CurrentCulture, s_downloadFormat, p * megabytes, megabytes);
            });
            var directory = Path.Combine(AppPaths.DataDirectory, "downloads");
            (msiPath, _) = await Task.Run(() => AppleDriverInstaller.DownloadAndVerifyAsync(s_http, package, directory, progress, token), token).ConfigureAwait(true);

            StepText = Strings.DriverStepConfirm;
            Progress = null;
            var logPath = Path.Combine(AppPaths.LogDirectory, string.Create(CultureInfo.InvariantCulture, $"amds-install-{DateTime.Now:yyyyMMdd-HHmmss}.log"));
            Directory.CreateDirectory(AppPaths.LogDirectory);
            var code = await ElevatedRunner.RunHelperAsync(ElevatedHelper.InstallDriverArguments(msiPath, logPath), token).ConfigureAwait(true);
            LogInstallFinished(code);
            await FinishInstallAsync(code, logPath).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            State = await QueryStateAsync().ConfigureAwait(true);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Driver download failed");
            // The cause (no connection, wrong clock …) comes from the shared classifier.
            Fail(Strings.DriverFailedDownload, ex);
        }
        catch (InvalidDataException ex)
        {
            // Size or signature didn't match: never install, never offer "install anyway".
            _logger.LogWarning(ex, "Driver package rejected");
            Fail(Strings.DriverFailedSignature, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "Driver install failed");
            Fail(Strings.DriverFailedGeneric, ex);
        }
        finally
        {
            StepText = null;
            Progress = null;
            TryDelete(msiPath);
        }
    }

    [RelayCommand]
    private async Task RepairAsync()
    {
        if (State == DriverSetupState.Working)
        {
            return;
        }

        State = DriverSetupState.Working;
        Message = null;
        StepText = Strings.DriverStepConfirm;
        try
        {
            var code = await ElevatedRunner.RunHelperAsync(ElevatedHelper.RepairServiceVerb).ConfigureAwait(true);
            LogRepairFinished(code);
            StepText = Strings.DriverStepStarting;
            var state = await WaitForReadyAsync().ConfigureAwait(true);
            State = state;
            if (state != DriverSetupState.Ready)
            {
                Message = code is null ? Strings.DriverCancelled : Strings.DriverRepairDidNotHelp;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "Service repair failed");
            Fail(Strings.DriverFailedGeneric, ex);
        }
        finally
        {
            StepText = null;
        }
    }

    [RelayCommand]
    private void OpenStore() => Open(s_storeApp.ToString());

    [RelayCommand]
    private void OpenLog()
    {
        if (LogPath is not null)
        {
            Open(LogPath);
        }
    }

    private async Task FinishInstallAsync(int? code, string logPath)
    {
        if (code is null)
        {
            State = await QueryStateAsync().ConfigureAwait(true);
            Message = Strings.DriverCancelled;
            return;
        }

        if (code == ElevatedHelper.SignatureRejected)
        {
            Fail(Strings.DriverFailedSignature);
            return;
        }

        switch (AppleDriverInstaller.OutcomeOf(code.Value))
        {
            case InstallOutcome.Installed:
                StepText = Strings.DriverStepStarting;
                State = await WaitForReadyAsync().ConfigureAwait(true);
                break;
            case InstallOutcome.InstalledRebootRequired:
                var state = await QueryStateAsync().ConfigureAwait(true);
                State = state == DriverSetupState.Ready ? state : DriverSetupState.RebootRequired;
                break;
            case InstallOutcome.Cancelled:
                State = await QueryStateAsync().ConfigureAwait(true);
                Message = Strings.DriverCancelled;
                break;
            case InstallOutcome.AnotherInstallRunning:
                State = await QueryStateAsync().ConfigureAwait(true);
                Message = Strings.DriverAnotherInstall;
                break;
            default:
                LogPath = logPath;
                Fail(string.Format(CultureInfo.CurrentCulture, s_failedCodeFormat, code.Value));
                break;
        }
    }

    /// <summary>The service needs a few seconds after install or start before usbmuxd answers.</summary>
    private async Task<DriverSetupState> WaitForReadyAsync()
    {
        var state = DriverSetupState.Checking;
        for (var attempt = 0; attempt < 15; attempt++)
        {
            state = await QueryStateAsync().ConfigureAwait(true);
            if (state == DriverSetupState.Ready)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
        }

        return state;
    }

    private async Task<DriverSetupState> QueryStateAsync()
    {
        try
        {
            var status = await AppleDriverStatus.QueryAsync().ConfigureAwait(true);
            Status = status;
            var state = status switch
            {
                { IsReady: true } => DriverSetupState.Ready,
                { Service: ServiceState.NotInstalled } => DriverSetupState.Missing,
                _ => DriverSetupState.ServiceProblem,
            };
#if DEBUG
            // UI testing without uninstalling the real driver: IDEVICESTUDIO_FAKE_DRIVER=Missing|ServiceProblem|Failed|RebootRequired
            if (Enum.TryParse<DriverSetupState>(Environment.GetEnvironmentVariable("IDEVICESTUDIO_FAKE_DRIVER"), out var fake))
            {
                state = fake;
            }
#endif
            LogChecked(state, status.Service, status.UsbmuxdReachable);
            return state;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            _logger.LogWarning(ex, "Driver check failed");
            return DriverSetupState.ServiceProblem;
        }
    }

    private void Fail(string message, Exception? error = null)
    {
        State = DriverSetupState.Failed;
        Message = null;
        Error = error is null ? UserError.Plain(message) : UserError.From(message, error);
    }

    private void Open(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "Opening a link or file failed");
        }
    }

    private static void TryDelete(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover download in our own data folder is harmless.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Installing Apple Mobile Device Support from catalog product {Product} ({Size} bytes)")]
    private partial void LogInstalling(string product, long size);

    [LoggerMessage(Level = LogLevel.Information, Message = "Driver install finished with {Code} (null = UAC declined)")]
    private partial void LogInstallFinished(int? code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Service repair finished with {Code} (null = UAC declined)")]
    private partial void LogRepairFinished(int? code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Driver check: {State} (service {Service}, usbmuxd {Reachable})")]
    private partial void LogChecked(DriverSetupState state, ServiceState service, bool reachable);

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient(HappyEyeballs.CreateHandler()) { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("iDeviceStudio/" + (typeof(DriverSetupViewModel).Assembly.GetName().Version?.ToString(3) ?? "0"));
        return http;
    }
}
