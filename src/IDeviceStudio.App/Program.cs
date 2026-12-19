using System.Globalization;
using Avalonia;
using IDeviceStudio.App.Elevation;
using IDeviceStudio.App.Settings;
using IDeviceStudio.App.ViewModels;
using IDeviceStudio.App.Views;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Core.Diagnostics;
using IDeviceStudio.Backup;
using IDeviceStudio.Core.Apps;
using IDeviceStudio.Devices.Apps;
using IDeviceStudio.Core.Media;
using IDeviceStudio.Devices.Media;
using IDeviceStudio.Backup.Browse;
using IDeviceStudio.Core.Backup;
using IDeviceStudio.Core.Firmware;
using IDeviceStudio.Core.Net;
using IDeviceStudio.Devices.Diagnostics;
using IDeviceStudio.Devices.Info;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Firmware;
using IDeviceStudio.Firmware.Downloads;
using IDeviceStudio.Firmware.Restore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Velopack;

namespace IDeviceStudio.App;

internal static class Program
{
    /// <summary>The Windows display language, before a language from the settings replaces it.</summary>
    internal static CultureInfo SystemUICulture { get; private set; } = CultureInfo.InvariantCulture;

    [STAThread]
    public static int Main(string[] args)
    {
        // Velopack's install/update/uninstall hooks run (and exit) here, before anything else.
        VelopackApp.Build().SetArgs(args).Run();

        // Elevated helper mode (started by the app itself through UAC): do the one job, no UI.
        if (ElevatedHelper.IsHelperCall(args))
        {
            return ElevatedHelper.Run(args);
        }

        SystemUICulture = CultureInfo.CurrentUICulture;
        ApplyLanguage(AppSettings.ReadLanguage(Path.Combine(AppPaths.DataDirectory, "settings.json")));

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            // The host logs its content root at start; that path contains the Windows user name and
            // the log files go into support bundles.
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
            .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture)
            .WriteTo.File(
                Path.Combine(AppPaths.LogDirectory, "idevicestudio-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                formatProvider: CultureInfo.InvariantCulture)
            .CreateLogger();

        try
        {
            using var host = CreateHost(args);
            host.Start();

            var exitCode = BuildAvaloniaApp(host.Services).StartWithClassicDesktopLifetime(args);

            host.StopAsync().GetAwaiter().GetResult();
            return exitCode;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Unhandled exception, terminating");
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    /// <summary>
    /// Only the UI language changes; dates and numbers keep following the Windows region settings.
    /// Runs before any string is read, so cached formats are in the right language.
    /// </summary>
    private static void ApplyLanguage(string? language)
    {
        if (language is null)
        {
            return;
        }

        var culture = CultureInfo.GetCultureInfo(language);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    private static IHost CreateHost(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddSerilog();

        builder.Services.AddSingleton<IDeviceManager, DeviceManager>();
        builder.Services.AddHostedService<DeviceManagerService>();
        builder.Services.AddSingleton<IDeviceInfoService, LockdownDeviceInfoService>();
        builder.Services.AddSingleton<IDeviceCatalog, DeviceCatalog>();
        builder.Services.AddSingleton<IDevicePowerService, DevicePowerService>();
        builder.Services.AddSingleton<ICrashReportService, AfcCrashReportService>();
        builder.Services.AddSingleton<ISyslogService, SyslogRelayService>();

        // Firmware: one client for ipsw.me and Apple's CDN (range requests); TSS gets its own (pinned CA).
        var userAgent = "iDeviceStudio/" + (typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0");
        var firmwareHttp = new HttpClient(HappyEyeballs.CreateHandler()) { Timeout = TimeSpan.FromSeconds(30) };
        firmwareHttp.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        builder.Services.AddSingleton<IFirmwareCatalog>(_ => new IpswMeCatalog(firmwareHttp));
        var tss = new TssSigningChecker(firmwareHttp, userAgent);
        builder.Services.AddSingleton<ISigningChecker>(tss);
        builder.Services.AddSingleton<IShshSaver>(tss);
        builder.Services.AddSingleton<IRestoreRunner>(_ => new IdeviceRestoreRunner(
            Path.Combine(AppContext.BaseDirectory, "idevicerestore.exe"),
            Path.Combine(AppPaths.DataDirectory, "restore-cache")));
        builder.Services.AddSingleton<IFirmwareStore>(sp =>
        {
            var settings = sp.GetRequiredService<AppSettings>();
            return new FirmwareStore(firmwareHttp, () => settings.EffectiveFirmwareDirectory);
        });

        builder.Services.AddSingleton<AppSettings>();
        builder.Services.AddSingleton<DriverSetupViewModel>();
        builder.Services.AddSingleton<UpdatesViewModel>();
        builder.Services.AddSingleton<SettingsPageViewModel>();
        builder.Services.AddSingleton<DevicesViewModel>();
        builder.Services.AddSingleton<DfuGuideViewModel>();
        builder.Services.AddSingleton<BackupPageViewModel>();
        builder.Services.AddSingleton<ContentPageViewModel>();
        builder.Services.AddSingleton<ToolsPageViewModel>();
        builder.Services.AddSingleton<IDeviceStudio.Core.Maintenance.IActivationService, IDeviceStudio.Devices.Maintenance.ActivationService>();
        builder.Services.AddSingleton<IDeviceStudio.Core.Maintenance.IEraseService, IDeviceStudio.Devices.Maintenance.McInstallEraseService>();
        builder.Services.AddSingleton<IDeviceStudio.Core.Profiles.IUpdateBlockService, IDeviceStudio.Devices.Profiles.McInstallUpdateBlockService>();
        builder.Services.AddSingleton<IAppService, InstallationProxyAppService>();
        builder.Services.AddSingleton<IPhotoService, AfcPhotoService>();
        builder.Services.AddSingleton<IFileService, AfcFileService>();
        builder.Services.AddSingleton<IBackupRunner>(_ => new IdeviceBackupRunner(Path.Combine(AppContext.BaseDirectory, "idevicebackup2.exe")));
        builder.Services.AddSingleton<IBackupCatalog, BackupCatalog>();
        builder.Services.AddSingleton<IBackupBrowser>(_ => new BackupBrowser(Path.Combine(Path.GetTempPath(), "iDeviceStudio")));
        builder.Services.AddSingleton<IContactReader>(_ => new IDeviceStudio.Backup.Contacts.AddressBookReader(Path.Combine(Path.GetTempPath(), "iDeviceStudio")));
        builder.Services.AddSingleton<DiagnosticsPageViewModel>();
        builder.Services.AddSingleton<FirmwarePageViewModel>();
        builder.Services.AddSingleton<MainWindowViewModel>();
        builder.Services.AddSingleton<MainWindow>();

        return builder.Build();
    }

    private static AppBuilder BuildAvaloniaApp(IServiceProvider services)
        => AppBuilder.Configure(() => new App(services))
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    // Used by the Avalonia previewer only.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
