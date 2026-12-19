using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.Settings;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>What goes to disk. Unknown or missing values fall back to the defaults.</summary>
internal sealed class AppSettingsData
{
    /// <summary>"en", "de" or null for the Windows display language.</summary>
    public string? Language { get; set; }

    public AppTheme Theme { get; set; }

    public bool ExpertMode { get; set; }

    /// <summary>Null for the default folder.</summary>
    public string? FirmwareDirectory { get; set; }

    /// <summary>Null for the default folder.</summary>
    public string? BackupDirectory { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettingsData))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;

/// <summary>
/// User settings in <c>%LocalAppData%\iDeviceStudio\settings.json</c>. Every change is saved at once;
/// a broken file is ignored (defaults) rather than blocking the start.
/// </summary>
public sealed partial class AppSettings : ObservableObject
{
    /// <summary>Languages with a translation. The first one is the fallback.</summary>
    public static readonly IReadOnlyList<string> SupportedLanguages = ["en", "de"];

    private readonly string _path;
    private readonly ILogger<AppSettings>? _logger;
    private bool _loading;

    public AppSettings(ILogger<AppSettings> logger)
        : this(Path.Combine(AppPaths.DataDirectory, "settings.json"), logger)
    {
    }

    internal AppSettings(string path, ILogger<AppSettings>? logger)
    {
        _path = path;
        _logger = logger;
        Load();
    }

    [ObservableProperty]
    public partial string? Language { get; set; }

    [ObservableProperty]
    public partial AppTheme Theme { get; set; }

    [ObservableProperty]
    public partial bool ExpertMode { get; set; }

    /// <summary>Folder chosen by the user for IPSW files; null for <see cref="AppPaths.FirmwareDirectory"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveFirmwareDirectory), nameof(IsDefaultFirmwareDirectory))]
    public partial string? FirmwareDirectory { get; set; }

    public string EffectiveFirmwareDirectory => FirmwareDirectory ?? AppPaths.FirmwareDirectory;

    public bool IsDefaultFirmwareDirectory => FirmwareDirectory is null;

    /// <summary>Folder chosen by the user for backups; null for <see cref="AppPaths.BackupDirectory"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveBackupDirectory), nameof(IsDefaultBackupDirectory))]
    public partial string? BackupDirectory { get; set; }

    public string EffectiveBackupDirectory => BackupDirectory ?? AppPaths.BackupDirectory;

    public bool IsDefaultBackupDirectory => BackupDirectory is null;

    /// <summary>Reads the language before the host (and its logging) exists, so the UI starts in it.</summary>
    internal static string? ReadLanguage(string path)
    {
        try
        {
            return File.Exists(path) ? Normalize(Deserialize(File.ReadAllText(path))?.Language) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public void ApplyTheme()
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = Theme switch
            {
                AppTheme.Light => ThemeVariant.Light,
                AppTheme.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
    }

    partial void OnThemeChanged(AppTheme value)
    {
        ApplyTheme();
        Save();
    }

    partial void OnLanguageChanged(string? value) => Save();

    partial void OnExpertModeChanged(bool value) => Save();

    partial void OnFirmwareDirectoryChanged(string? value) => Save();

    partial void OnBackupDirectoryChanged(string? value) => Save();

    private static string? Normalize(string? language)
        => language is not null && SupportedLanguages.Contains(language) ? language : null;

    private static AppSettingsData? Deserialize(string json)
        => JsonSerializer.Deserialize(json, SettingsJsonContext.Default.AppSettingsData);

    private void Load()
    {
        AppSettingsData? data = null;
        try
        {
            if (File.Exists(_path))
            {
                data = Deserialize(File.ReadAllText(_path));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger?.LogWarning(ex, "Settings could not be read, using defaults");
        }

        _loading = true;
        try
        {
            Language = Normalize(data?.Language);
            Theme = data is not null && Enum.IsDefined(data.Theme) ? data.Theme : AppTheme.System;
            ExpertMode = data?.ExpertMode ?? false;
            FirmwareDirectory = string.IsNullOrWhiteSpace(data?.FirmwareDirectory) ? null : data.FirmwareDirectory;
            BackupDirectory = string.IsNullOrWhiteSpace(data?.BackupDirectory) ? null : data.BackupDirectory;
        }
        finally
        {
            _loading = false;
        }
    }

    private void Save()
    {
        if (_loading)
        {
            return;
        }

        var data = new AppSettingsData { Language = Language, Theme = Theme, ExpertMode = ExpertMode, FirmwareDirectory = FirmwareDirectory, BackupDirectory = BackupDirectory };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

            // Write next to it and swap, so a crash mid-write never leaves half a file.
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(data, SettingsJsonContext.Default.AppSettingsData));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Settings could not be saved");
        }
    }
}
