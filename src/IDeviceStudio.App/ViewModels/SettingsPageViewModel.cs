using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.App.Settings;
using IDeviceStudio.Native;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

/// <summary>One entry of a settings ComboBox.</summary>
public sealed record SettingChoice(string Key, string Label);

public sealed partial class SettingsPageViewModel : PageViewModel
{
    private const string SystemKey = "system";

    private static readonly CompositeFormat s_systemLanguage = CompositeFormat.Parse(Strings.SettingsLanguageSystemFormat);
    private static readonly CompositeFormat s_version = CompositeFormat.Parse(Strings.SettingsVersionFormat);
    private static readonly CompositeFormat s_logsExported = CompositeFormat.Parse(Strings.SettingsLogsExportedFormat);

    private readonly ILogger<SettingsPageViewModel> _logger;

    /// <summary>The language the UI was started in; changing it needs a restart.</summary>
    private readonly string? _startLanguage;

    public SettingsPageViewModel(AppSettings settings, DriverSetupViewModel driverSetup, UpdatesViewModel updates, ILogger<SettingsPageViewModel> logger)
    {
        Updates = updates;
        Settings = settings;
        DriverSetup = driverSetup;
        _logger = logger;
        _startLanguage = settings.Language;

        Languages =
        [
            new(SystemKey, string.Format(CultureInfo.CurrentCulture, s_systemLanguage, LanguageName(Program.SystemUICulture))),
            new("en", "English"),
            new("de", "Deutsch"),
        ];
        Themes =
        [
            new(nameof(AppTheme.System), Strings.SettingsThemeSystem),
            new(nameof(AppTheme.Light), Strings.SettingsThemeLight),
            new(nameof(AppTheme.Dark), Strings.SettingsThemeDark),
        ];

        SelectedLanguage = Languages.First(l => l.Key == (settings.Language ?? SystemKey));
        SelectedTheme = Themes.First(t => t.Key == settings.Theme.ToString());

        // Informational version keeps the pre-release tag ("0.1.0-beta.2"); drop the "+commit" suffix.
        var assembly = typeof(SettingsPageViewModel).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        AppVersion = informational?.Split('+')[0] ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        VersionText = string.Format(CultureInfo.CurrentCulture, s_version, AppVersion);
    }

    public AppSettings Settings { get; }

    public DriverSetupViewModel DriverSetup { get; }

    public IReadOnlyList<SettingChoice> Languages { get; }

    public IReadOnlyList<SettingChoice> Themes { get; }

    public UpdatesViewModel Updates { get; }

    [ObservableProperty]
    public partial SettingChoice SelectedLanguage { get; set; }

    [ObservableProperty]
    public partial SettingChoice SelectedTheme { get; set; }

    [ObservableProperty]
    public partial string? SupportMessage { get; private set; }

    [ObservableProperty]
    public partial bool IsExporting { get; private set; }

    [ObservableProperty]
    public partial UserError? SupportError { get; private set; }

    public bool IsRestartNeeded => Settings.Language != _startLanguage;

    public string AppVersion { get; }

    public string VersionText { get; }

    public string NativeVersionText { get; } = Describe(() => $"libimobiledevice {NativeLibraries.LibIMobileDeviceVersion} · libplist {NativeLibraries.LibPlistVersion}");

    public string DataFolder { get; } = AppPaths.DataDirectory;

    /// <summary>Set by the view: asks for the zip's location, returns its local path.</summary>
    public Func<string, Task<string?>>? PickSaveFile { get; set; }

    partial void OnSelectedLanguageChanged(SettingChoice value)
    {
        Settings.Language = value.Key == SystemKey ? null : value.Key;
        OnPropertyChanged(nameof(IsRestartNeeded));
    }

    partial void OnSelectedThemeChanged(SettingChoice value)
        => Settings.Theme = Enum.TryParse<AppTheme>(value.Key, out var theme) ? theme : AppTheme.System;

    [RelayCommand]
    private void Restart()
    {
        if (Environment.ProcessPath is not { } exe
            || Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })?.Dispose();
            desktop.Shutdown();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "Restart failed");
        }
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        Open(AppPaths.LogDirectory);
    }

    [RelayCommand]
    private void OpenDataFolder() => Open(AppPaths.DataDirectory);

    /// <summary>Set by the view: asks the user for a folder.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    [RelayCommand]
    private async Task ChangeFirmwareFolderAsync()
    {
        if (PickFolder is null)
        {
            return;
        }

        var folder = await PickFolder().ConfigureAwait(true);
        if (!string.IsNullOrEmpty(folder))
        {
            Settings.FirmwareDirectory = string.Equals(Path.GetFullPath(folder).TrimEnd('\\'), AppPaths.FirmwareDirectory, StringComparison.OrdinalIgnoreCase) ? null : folder;
        }
    }

    [RelayCommand]
    private void UseDefaultFirmwareFolder() => Settings.FirmwareDirectory = null;

    [RelayCommand]
    private void OpenFirmwareFolder()
    {
        try
        {
            Directory.CreateDirectory(Settings.EffectiveFirmwareDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Creating the firmware folder failed");
        }

        Open(Settings.EffectiveFirmwareDirectory);
    }

    [RelayCommand]
    private async Task ChangeBackupFolderAsync()
    {
        if (PickFolder is null)
        {
            return;
        }

        var folder = await PickFolder().ConfigureAwait(true);
        if (!string.IsNullOrEmpty(folder))
        {
            Settings.BackupDirectory = string.Equals(Path.GetFullPath(folder).TrimEnd('\\'), AppPaths.BackupDirectory, StringComparison.OrdinalIgnoreCase) ? null : folder;
        }
    }

    [RelayCommand]
    private void UseDefaultBackupFolder() => Settings.BackupDirectory = null;

    [RelayCommand]
    private void OpenBackupFolder()
    {
        try
        {
            Directory.CreateDirectory(Settings.EffectiveBackupDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Creating the backup folder failed");
        }

        Open(Settings.EffectiveBackupDirectory);
    }

    [RelayCommand]
    private void OpenLicenses() => Open(Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt"));

    /// <summary>The app's own license (GPL-3.0), shipped as LICENSE.txt next to the exe.</summary>
    [RelayCommand]
    private void OpenAppLicense() => Open(Path.Combine(AppContext.BaseDirectory, "LICENSE.txt"));

    [RelayCommand]
    private void OpenSourceCode() => Open(AppLinks.SourceRepository.AbsoluteUri);

    [RelayCommand]
    private async Task ExportLogsAsync()
    {
        if (PickSaveFile is null || IsExporting)
        {
            return;
        }

        var suggested = string.Create(CultureInfo.InvariantCulture, $"idevicestudio-support-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        var path = await PickSaveFile(suggested).ConfigureAwait(true);
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        IsExporting = true;
        SupportMessage = null;
        SupportError = null;
        try
        {
            var info = SupportBundle.DescribeSystem(AppVersion, NativeVersionText);
            await Task.Run(() => SupportBundle.CreateAsync(path, info)).ConfigureAwait(true);
            SupportMessage = string.Format(CultureInfo.CurrentCulture, s_logsExported, Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Support bundle export failed");
            SupportError = UserError.From(Strings.SettingsLogsExportFailed, ex);
        }
        finally
        {
            IsExporting = false;
        }
    }

    private void Open(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            // No path in the log: it contains the Windows user name.
            _logger.LogWarning(ex, "Opening a folder or file failed");
        }
    }

    /// <summary>"Deutsch" rather than "Deutsch (Deutschland)": the region doesn't change our texts.</summary>
    private static string LanguageName(CultureInfo culture)
    {
        var neutral = culture.IsNeutralCulture || culture.Parent == CultureInfo.InvariantCulture ? culture : culture.Parent;
        var name = neutral.NativeName;
        return name.Length > 0 ? char.ToUpper(name[0], neutral) + name[1..] : name;
    }

    private static string Describe(Func<string> versions)
    {
        try
        {
            return versions();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return "?";
        }
    }
}
