using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.App.Settings;
using IDeviceStudio.Core.Backup;
using IDeviceStudio.Core.Devices;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

public enum EncryptionForm
{
    None,
    Enable,
    Disable,
    Change,
}

public enum BackupOperation
{
    Backup,
    Restore,
}

public enum BackupRunState
{
    Idle,
    Running,
    Succeeded,
    Failed,
}

/// <summary>
/// Backup page: what exists for the selected device, an estimate before starting, and the running backup.
/// One backup at a time; it keeps running when the user switches pages.
/// </summary>
public sealed partial class BackupPageViewModel : PageViewModel, IDisposable
{
    private const int MaxLogLines = 300;

    private static readonly CompositeFormat s_percentFormat = CompositeFormat.Parse(Strings.PercentFormat);
    private static readonly CompositeFormat s_elapsedFormat = CompositeFormat.Parse(Strings.RestoreElapsedFormat);
    private static readonly CompositeFormat s_lastFormat = CompositeFormat.Parse(Strings.BackupLastFormat);
    private static readonly CompositeFormat s_estimateFormat = CompositeFormat.Parse(Strings.BackupEstimateFormat);
    private static readonly CompositeFormat s_freeFormat = CompositeFormat.Parse(Strings.BackupFreeFormat);
    private static readonly CompositeFormat s_doneFormat = CompositeFormat.Parse(Strings.BackupDoneFormat);
    private static readonly CompositeFormat s_restoreFormat = CompositeFormat.Parse(Strings.BackupRestoreFormat);
    private static readonly CompositeFormat s_transferFormat = CompositeFormat.Parse(Strings.BackupTransferFormat);
    private static readonly CompositeFormat s_tooNewFormat = CompositeFormat.Parse(Strings.BackupRestoreTooNewFormat);
    private static readonly CompositeFormat s_exitCodeFormat = CompositeFormat.Parse(Strings.RestoreExitCodeFormat);

    private readonly IDeviceInfoService _info;
    private readonly IBackupRunner _runner;
    private readonly IBackupCatalog _catalog;
    private readonly AppSettings _settings;
    private readonly ILogger<BackupPageViewModel> _logger;
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _ticker;
    private readonly List<string> _log = [];
    private DeviceItemViewModel? _watched;
    private CancellationTokenSource? _cts;
    private int _loadVersion;
    private FindMyStatus _findMy;

    private readonly IBackupBrowser _browser;
    private readonly IContactReader _contactReader;
    private readonly IDeviceCatalog _devices;

    public BackupPageViewModel(DevicesViewModel devices, IDeviceInfoService info, IBackupRunner runner, IBackupCatalog catalog, IBackupBrowser browser, IContactReader contacts, IDeviceCatalog deviceCatalog, AppSettings settings, ILogger<BackupPageViewModel> logger)
    {
        _browser = browser;
        _contactReader = contacts;
        _devices = deviceCatalog;
        Devices = devices;
        _info = info;
        _runner = runner;
        _catalog = catalog;
        _settings = settings;
        _logger = logger;
        _ticker = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick());
        devices.PropertyChanged += OnDevicesChanged;
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppSettings.EffectiveBackupDirectory))
            {
                OnPropertyChanged(nameof(Location));
                _ = LoadAsync();
                _ = RefreshBackupsAsync();
            }
        };
        Watch(devices.Selected);
        _ = RefreshBackupsAsync();
    }

    // ---- Backups on this computer, browser ----

    public ObservableCollection<BackupRowViewModel> Backups { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOfferRestore), nameof(ShowRestoreCard))]
    public partial bool HasBackups { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBrowsing))]
    public partial BackupBrowserViewModel? Browser { get; private set; }

    public bool IsBrowsing => Browser is not null;

    private async Task RefreshBackupsAsync()
    {
        try
        {
            var list = await _browser.ListAsync(Location).ConfigureAwait(true);
            var selected = RestoreSource?.Summary.Udid;
            Backups.Clear();
            foreach (var summary in list)
            {
                Backups.Add(new BackupRowViewModel(summary, _devices));
            }

            RestoreSource = Backups.FirstOrDefault(b => b.Summary.Udid == selected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Backups.Clear();
        }

        HasBackups = Backups.Count > 0;
    }

    [RelayCommand]
    private void AskDelete(BackupRowViewModel? row)
    {
        foreach (var other in Backups)
        {
            other.IsConfirmingDelete = ReferenceEquals(other, row);
        }
    }

    [RelayCommand]
    private static void CancelDelete(BackupRowViewModel? row)
    {
        if (row is not null)
        {
            row.IsConfirmingDelete = false;
        }
    }

    /// <summary>Deletes a backup folder. Only folders directly inside the backup folder that look like a backup.</summary>
    [RelayCommand]
    private async Task DeleteAsync(BackupRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        row.IsConfirmingDelete = false;
        var path = Path.GetFullPath(row.Summary.Path);
        var parent = Path.GetDirectoryName(path);
        var busy = IsRunning && Device is { } device && string.Equals(device.Udid, row.Summary.Udid, StringComparison.OrdinalIgnoreCase);
        if (busy || parent is null || !string.Equals(Path.GetFullPath(Location).TrimEnd('\\'), parent.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            || !File.Exists(Path.Combine(path, "Manifest.plist")))
        {
            return;
        }

        row.IsDeleting = true;
        try
        {
            await Task.Run(() => Directory.Delete(path, recursive: true)).ConfigureAwait(true);
            LogBackupDeleted();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = UserError.From(Strings.BackupDeleteFailed, ex);
            LogException(ex);
        }
        finally
        {
            row.IsDeleting = false;
        }

        await RefreshBackupsAsync().ConfigureAwait(true);
        await LoadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private async Task BrowseAsync(BackupRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        var browser = new BackupBrowserViewModel(row, _browser, _contactReader, _logger);
        browser.Closed += (_, _) => Browser = null;
        Browser = browser;
        await browser.StartAsync().ConfigureAwait(true);
    }

    public DevicesViewModel Devices { get; }

    /// <summary>The device being backed up, or the selected one.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDevice), nameof(DeviceTitle), nameof(CanBackup), nameof(NeedsTrust), nameof(IsLegacyDevice))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    public partial DeviceItemViewModel? Device { get; private set; }

    public bool HasDevice => Device is not null;

    public string DeviceTitle => Device?.Title ?? string.Empty;

    public bool NeedsTrust => Device is { IsOk: false } && !IsRunning;

    public string Location => _settings.EffectiveBackupDirectory;

    // ---- Before starting ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastBackup), nameof(LastBackupText), nameof(NoBackupYet))]
    public partial BackupInfo? Existing { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoBackupYet))]
    public partial bool IsLoadingInfo { get; private set; }

    public bool HasLastBackup => Existing?.LastBackup is not null;

    public bool NoBackupYet => !IsLoadingInfo && Existing?.LastBackup is null && Device is { IsOk: true };

    public string LastBackupText => Existing is { LastBackup: { } last } info
        ? string.Format(CultureInfo.CurrentCulture, s_lastFormat, last.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), FirmwareDownloadViewModel.FormatBytes(info.SizeBytes))
        : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEstimate))]
    public partial string? EstimateText { get; private set; }

    public bool HasEstimate => EstimateText is not null;

    [ObservableProperty]
    public partial string? FreeText { get; private set; }

    /// <summary>Less free space than the device has in use: the backup may not fit.</summary>
    [ObservableProperty]
    public partial bool SpaceWarning { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEncryption), nameof(EncryptionText), nameof(IsEncryptionOn), nameof(IsEncryptionOff), nameof(ShowEncryptionActions))]
    public partial bool? WillEncrypt { get; private set; }

    public bool HasEncryption => WillEncrypt is not null && CanBackup;

    public string? EncryptionText => WillEncrypt switch
    {
        true => Strings.BackupEncrypted,
        false => Strings.BackupNotEncrypted,
        null => null,
    };

    public bool IsEncryptionOn => WillEncrypt == true;

    public bool IsEncryptionOff => WillEncrypt == false;

    // ---- Encryption form (passwords live only in these fields and are cleared after every attempt) ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasForm), nameof(IsEnableForm), nameof(IsDisableForm), nameof(IsChangeForm), nameof(NeedsCurrent), nameof(NeedsNew), nameof(ApplyText), nameof(ShowEncryptionActions))]
    [NotifyCanExecuteChangedFor(nameof(ApplyEncryptionCommand))]
    public partial EncryptionForm Form { get; private set; }

    public bool HasForm => Form != EncryptionForm.None;

    public bool IsEnableForm => Form == EncryptionForm.Enable;

    public bool IsDisableForm => Form == EncryptionForm.Disable;

    public bool IsChangeForm => Form == EncryptionForm.Change;

    public bool NeedsCurrent => Form is EncryptionForm.Disable or EncryptionForm.Change;

    public bool NeedsNew => Form is EncryptionForm.Enable or EncryptionForm.Change;

    public bool ShowEncryptionActions => !HasForm && WillEncrypt is not null;

    public string ApplyText => Form switch
    {
        EncryptionForm.Enable => Strings.BackupEncryptEnable,
        EncryptionForm.Disable => Strings.BackupEncryptDisable,
        _ => Strings.BackupPasswordChange,
    };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyEncryptionCommand))]
    public partial string CurrentPassword { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordsDiffer))]
    [NotifyCanExecuteChangedFor(nameof(ApplyEncryptionCommand))]
    public partial string NewPassword { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordsDiffer))]
    [NotifyCanExecuteChangedFor(nameof(ApplyEncryptionCommand))]
    public partial string ConfirmPassword { get; set; } = string.Empty;

    public bool PasswordsDiffer => ConfirmPassword.Length > 0 && NewPassword != ConfirmPassword;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanBackup))]
    [NotifyCanExecuteChangedFor(nameof(ApplyEncryptionCommand), nameof(StartCommand))]
    public partial bool IsApplying { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPasswordMessage))]
    public partial string? PasswordMessage { get; private set; }

    public bool HasPasswordMessage => PasswordMessage is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPasswordError))]
    public partial UserError? PasswordError { get; private set; }

    public bool HasPasswordError => PasswordError is not null;

    private bool CanApply => !IsApplying && Device is { IsOk: true } && !IsRunning && Form switch
    {
        EncryptionForm.Enable => NewPassword.Length > 0 && NewPassword == ConfirmPassword,
        EncryptionForm.Disable => CurrentPassword.Length > 0,
        EncryptionForm.Change => CurrentPassword.Length > 0 && NewPassword.Length > 0 && NewPassword == ConfirmPassword,
        _ => false,
    };

    [RelayCommand]
    private void ShowEnable() => OpenForm(EncryptionForm.Enable);

    [RelayCommand]
    private void ShowDisable() => OpenForm(EncryptionForm.Disable);

    [RelayCommand]
    private void ShowChange() => OpenForm(EncryptionForm.Change);

    [RelayCommand]
    private void CancelForm()
    {
        ClearPasswords();
        Form = EncryptionForm.None;
        PasswordError = null;
    }

    private void OpenForm(EncryptionForm form)
    {
        ClearPasswords();
        PasswordMessage = null;
        PasswordError = null;
        Form = form;
    }

    private void ClearPasswords()
    {
        CurrentPassword = string.Empty;
        NewPassword = string.Empty;
        ConfirmPassword = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyEncryptionAsync()
    {
        if (Device is not { IsOk: true } device)
        {
            return;
        }

        var form = Form;
        var current = CurrentPassword;
        var next = NewPassword;
        ClearPasswords();
        IsApplying = true;
        PasswordError = null;
        PasswordMessage = null;
        try
        {
            var result = form switch
            {
                EncryptionForm.Enable => await _runner.SetEncryptionAsync(device.Udid, enable: true, next).ConfigureAwait(true),
                EncryptionForm.Disable => await _runner.SetEncryptionAsync(device.Udid, enable: false, current).ConfigureAwait(true),
                _ => await _runner.ChangePasswordAsync(device.Udid, current, next).ConfigureAwait(true),
            };
            LogPassword(form, result.Outcome, result.Detail);
            switch (result.Outcome)
            {
                case PasswordOutcome.Succeeded:
                    Form = EncryptionForm.None;
                    PasswordMessage = form switch
                    {
                        EncryptionForm.Enable => Strings.BackupEncryptEnabled,
                        EncryptionForm.Disable => Strings.BackupEncryptDisabled,
                        _ => Strings.BackupPasswordChanged,
                    };
                    break;
                case PasswordOutcome.WrongPassword:
                    PasswordError = UserError.Plain(Strings.BackupWrongPassword);
                    break;
                case PasswordOutcome.AlreadyInState:
                    Form = EncryptionForm.None;
                    PasswordError = UserError.Plain(Strings.BackupEncryptAlreadyInState);
                    break;
                default:
                    PasswordError = new UserError(Strings.BackupPasswordFailed, Strings.BackupFailedHint, result.Detail);
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            PasswordError = UserError.From(Strings.BackupPasswordFailed, ex);
            LogException(ex);
        }
        finally
        {
            IsApplying = false;
        }

        await LoadAsync().ConfigureAwait(true);
        await RefreshBackupsAsync().ConfigureAwait(true);
    }

    // ---- Running / result ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsSucceeded), nameof(IsFailed), nameof(CanBackup), nameof(NeedsTrust), nameof(IsLegacyDevice), nameof(ShowSetup), nameof(CanOfferRestore), nameof(ShowRestoreCard), nameof(HasEncryption))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StartRestoreCommand))]
    public partial BackupRunState State { get; private set; }

    public bool IsRunning => State == BackupRunState.Running;

    public bool IsSucceeded => State == BackupRunState.Succeeded;

    public bool IsFailed => State == BackupRunState.Failed;

    public bool ShowSetup => !IsRunning;

    public bool CanBackup => Device is { IsOk: true, IsLegacy: false } && !IsRunning && !IsApplying;

    /// <summary>iOS 3 has no mobilebackup2.</summary>
    public bool IsLegacyDevice => Device is { IsLegacy: true } && !IsRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    public partial BackupOperation Operation { get; private set; }

    /// <summary>A backup can stop anytime; a restore is left to finish (the device would end up half restored).</summary>
    public bool CanCancel => Operation == BackupOperation.Backup;

    // ---- Restore (destructive: explicit confirmation, Find My check) ----

    public bool CanOfferRestore => HasBackups && CanBackup && !ShowRestoreForm;

    public bool ShowRestoreCard => HasBackups && CanBackup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOfferRestore))]
    public partial bool ShowRestoreForm { get; private set; }

    /// <summary>Any backup in the folder: the device's own, or another device's (transfer).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RestoreText), nameof(RestoreNeedsPassword), nameof(IsTransfer), nameof(SourceTooNew), nameof(SourceTooNewText))]
    [NotifyCanExecuteChangedFor(nameof(StartRestoreCommand))]
    public partial BackupRowViewModel? RestoreSource { get; set; }

    public string RestoreText => RestoreSource?.Summary is { } source
        ? string.Format(CultureInfo.CurrentCulture, IsTransfer ? s_transferFormat : s_restoreFormat, source.LastBackup?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? "–", RestoreSource.Title)
        : string.Empty;

    public bool RestoreNeedsPassword => RestoreSource?.IsEncrypted == true;

    /// <summary>The backup comes from another device: data transfer.</summary>
    public bool IsTransfer => RestoreSource is { } source && Device is { } device
        && !string.Equals(source.Summary.Udid, device.Udid, StringComparison.OrdinalIgnoreCase);

    /// <summary>iOS refuses backups made on a newer iOS version than the target runs.</summary>
    public bool SourceTooNew => Version.TryParse(Pad(RestoreSource?.Summary.ProductVersion), out var source)
        && Version.TryParse(Pad(Device?.Snapshot.ProductVersion), out var target)
        && source > target;

    public string SourceTooNewText => SourceTooNew
        ? string.Format(CultureInfo.CurrentCulture, s_tooNewFormat, RestoreSource!.Summary.ProductVersion, Device!.Snapshot.ProductVersion)
        : string.Empty;

    private static string? Pad(string? version) => version is null ? null : version.Contains('.', StringComparison.Ordinal) ? version : version + ".0";

    public bool FindMyBlocks => _findMy == FindMyStatus.On;

    public string FindMyText => _findMy switch
    {
        FindMyStatus.On => Strings.BackupRestoreFindMyOn,
        FindMyStatus.Off => Strings.BackupRestoreFindMyOff,
        _ => Strings.BackupRestoreFindMyUnknown,
    };

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartRestoreCommand))]
    public partial string RestorePassword { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartRestoreCommand))]
    public partial bool RestoreConfirmed { get; set; }

    private bool CanStartRestore => CanBackup && ShowRestoreForm && RestoreConfirmed && !FindMyBlocks
        && RestoreSource is not null && !SourceTooNew && (!RestoreNeedsPassword || RestorePassword.Length > 0);

    partial void OnRestoreSourceChanged(BackupRowViewModel? value)
    {
        RestorePassword = string.Empty;
        RestoreConfirmed = false;
    }

    [RelayCommand]
    private void OpenRestore()
    {
        RestoreSource = Backups.FirstOrDefault(b => string.Equals(b.Summary.Udid, Device?.Udid, StringComparison.OrdinalIgnoreCase)) ?? Backups.FirstOrDefault();
        RestorePassword = string.Empty;
        RestoreConfirmed = false;
        ShowRestoreForm = true;
        _ = LoadAsync();
    }

    [RelayCommand]
    private void CloseRestore()
    {
        RestorePassword = string.Empty;
        RestoreConfirmed = false;
        ShowRestoreForm = false;
    }

    [RelayCommand(CanExecute = nameof(CanStartRestore))]
    private async Task StartRestoreAsync()
    {
        if (Device is not { IsOk: true } device)
        {
            return;
        }

        if (RestoreSource is not { } source)
        {
            return;
        }

        var password = RestoreNeedsPassword ? RestorePassword : null;
        var transfer = IsTransfer;
        CloseRestore();
        Operation = BackupOperation.Restore;
        BeginRun();
        LogRestoreStarted(password is not null, transfer);
        var progress = new Progress<BackupProgress>(OnProgress);
        try
        {
            var result = await _runner.RestoreAsync(new RestoreBackupRequest(device.Udid, Location, source.Summary.Udid, password), progress, line => Dispatcher.UIThread.Post(() => AddLog(line)), CancellationToken.None).ConfigureAwait(true);
            if (result.Succeeded)
            {
                State = BackupRunState.Succeeded;
                ResultText = Strings.BackupRestoreDone;
                LogRestoreFinished(_clock.Elapsed.TotalSeconds);
            }
            else
            {
                State = BackupRunState.Failed;
                var detail = result.Error ?? string.Format(CultureInfo.CurrentCulture, s_exitCodeFormat, result.ExitCode);
                Error = detail.Contains("207", StringComparison.Ordinal)
                    ? UserError.Plain(Strings.BackupWrongPassword)
                    : detail.Contains("Find My", StringComparison.OrdinalIgnoreCase)
                        ? new UserError(Strings.BackupRestoreFailed, Strings.BackupRestoreFindMyOn, detail)
                        : new UserError(Strings.BackupRestoreFailed, Strings.BackupFailedHint, detail);
                LogFailed(result.ExitCode, string.Join('\n', _log.TakeLast(30)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            State = BackupRunState.Failed;
            Error = UserError.From(Strings.BackupRestoreFailed, ex);
            LogException(ex);
        }
        finally
        {
            EndRun();
        }
    }

    private void BeginRun()
    {
        _log.Clear();
        LogText = string.Empty;
        Error = null;
        ResultText = null;
        Percent = 0;
        PercentText = null;
        IsIndeterminate = true;
        PhaseText = Strings.BackupPhasePreparing;
        State = BackupRunState.Running;
        _clock.Restart();
        _ticker.Start();
        Tick();
    }

    private void EndRun()
    {
        _ticker.Stop();
        _clock.Stop();

        // A new or updated backup folder: the list below shows it right away.
        _ = RefreshBackupsAsync();
        if (!ReferenceEquals(Devices.Selected, Device))
        {
            Watch(Devices.Selected);
            _ = LoadAsync();
        }
    }

    [ObservableProperty]
    public partial string PhaseText { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial double Percent { get; private set; }

    [ObservableProperty]
    public partial string? PercentText { get; private set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; private set; } = true;

    [ObservableProperty]
    public partial string? ElapsedText { get; private set; }

    [ObservableProperty]
    public partial string? ResultText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLog))]
    public partial string LogText { get; private set; } = string.Empty;

    public bool HasLog => LogText.Length > 0;

    public override void OnNavigatedTo() => _ = LoadAsync();

    private void OnDevicesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevicesViewModel.Selected) && !IsRunning)
        {
            Watch(Devices.Selected);
            State = BackupRunState.Idle;
            CancelForm();
            CloseRestore();
            PasswordMessage = null;
            _ = LoadAsync();
        }
    }

    private void Watch(DeviceItemViewModel? device)
    {
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnDeviceChanged;
        }

        _watched = device;
        if (device is not null)
        {
            device.PropertyChanged += OnDeviceChanged;
        }

        Device = device;
    }

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceItemViewModel.Snapshot) or "")
        {
            var wasReady = CanBackup;
            OnPropertyChanged(nameof(CanBackup));
            OnPropertyChanged(nameof(CanOfferRestore));
            OnPropertyChanged(nameof(ShowRestoreCard));
            OnPropertyChanged(nameof(HasEncryption));
            StartRestoreCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(NeedsTrust));
            OnPropertyChanged(nameof(IsLegacyDevice));
            OnPropertyChanged(nameof(NoBackupYet));
            StartCommand.NotifyCanExecuteChanged();
            if (!wasReady && CanBackup)
            {
                _ = LoadAsync();
            }
        }
    }

    /// <summary>Existing backup, size estimate, free space and encryption for the selected device.</summary>
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        var device = Device;
        Existing = null;
        EstimateText = null;
        FreeText = null;
        SpaceWarning = false;
        WillEncrypt = null;
        if (device is null || !device.IsOk)
        {
            return;
        }

        IsLoadingInfo = true;
        try
        {
            var existing = await _catalog.FindAsync(Location, device.Udid).ConfigureAwait(true);
            // Always fresh: the encryption state changes from this page.
            var details = await _info.ReadDetailsAsync(device.Udid).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            Existing = existing;
            long? free = TryFreeSpace(Location);
            if (details.StorageUsed is { } used)
            {
                EstimateText = string.Format(CultureInfo.CurrentCulture, s_estimateFormat, FirmwareDownloadViewModel.FormatBytes(used));
                SpaceWarning = free is { } f && f < used;
            }

            FreeText = free is { } bytes ? string.Format(CultureInfo.CurrentCulture, s_freeFormat, FirmwareDownloadViewModel.FormatBytes(bytes)) : null;
            WillEncrypt = details.BackupWillEncrypt;
            _findMy = details.FindMy;
            OnPropertyChanged(nameof(FindMyBlocks));
            OnPropertyChanged(nameof(FindMyText));
            StartRestoreCommand.NotifyCanExecuteChanged();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
            or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.IDeviceException)
        {
            LogLoadFailed(ex);
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoadingInfo = false;
            }
        }
    }

    private static long? TryFreeSpace(string directory)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanBackup))]
    private async Task StartAsync()
    {
        if (Device is not { IsOk: true } device)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        Operation = BackupOperation.Backup;
        BeginRun();
        LogStarted();

        var progress = new Progress<BackupProgress>(OnProgress);
        try
        {
            var result = await _runner.BackupAsync(new BackupRequest(device.Udid, Location), progress, line => Dispatcher.UIThread.Post(() => AddLog(line)), _cts.Token).ConfigureAwait(true);
            var seconds = _clock.Elapsed.TotalSeconds;
            if (result.Succeeded)
            {
                State = BackupRunState.Succeeded;
                LogFinished(seconds, result.FileCount);
                await LoadAsync().ConfigureAwait(true);
                ResultText = string.Format(CultureInfo.CurrentCulture, s_doneFormat, FirmwareDownloadViewModel.FormatBytes(Existing?.SizeBytes ?? 0), FormatElapsed(_clock.Elapsed));
            }
            else
            {
                State = BackupRunState.Failed;
                var detail = result.Error ?? string.Format(CultureInfo.CurrentCulture, s_exitCodeFormat, result.ExitCode);
                Error = new UserError(Strings.BackupFailed, Strings.BackupFailedHint, detail);
                LogFailed(result.ExitCode, string.Join('\n', _log.TakeLast(30)));
            }
        }
        catch (OperationCanceledException)
        {
            State = BackupRunState.Failed;
            Error = UserError.Plain(Strings.BackupCancelled);
            LogCancelled();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            State = BackupRunState.Failed;
            Error = UserError.From(Strings.BackupFailed, ex);
            LogException(ex);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            EndRun();
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void OpenFolder()
    {
        var path = Existing?.Path ?? Location;
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            LogLoadFailed(ex);
        }
    }

    private void OnProgress(BackupProgress p)
    {
        PhaseText = p.Phase switch
        {
            BackupPhase.Preparing => Strings.BackupPhasePreparing,
            BackupPhase.Transferring => Operation == BackupOperation.Restore ? Strings.BackupPhaseRestoring : Strings.BackupPhaseTransferring,
            _ => Strings.BackupPhaseFinishing,
        };
        IsIndeterminate = p.Fraction is null || p.Phase == BackupPhase.Finishing;
        if (p.Fraction is { } fraction)
        {
            Percent = 100 * fraction;
            PercentText = string.Format(CultureInfo.CurrentCulture, s_percentFormat, Math.Round(Percent));
        }
    }

    private void Tick() => ElapsedText = string.Format(CultureInfo.CurrentCulture, s_elapsedFormat, FormatElapsed(_clock.Elapsed));

    private static string FormatElapsed(TimeSpan elapsed) => elapsed.ToString(elapsed.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    private void AddLog(string line)
    {
        _log.Add(line);
        if (_log.Count > MaxLogLines)
        {
            _log.RemoveRange(0, _log.Count - MaxLogLines);
        }

        LogText = string.Join('\n', _log);
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _ticker.Stop();
    }

    /// <summary>The detail is the tool's last output line, already redacted (never contains a password).</summary>
    [LoggerMessage(Level = LogLevel.Information, Message = "Backup encryption {Form}: {Outcome} {Detail}")]
    private partial void LogPassword(EncryptionForm form, PasswordOutcome outcome, string? detail);

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup deleted")]
    private partial void LogBackupDeleted();

    [LoggerMessage(Level = LogLevel.Information, Message = "Restore from backup started (encrypted: {Encrypted}, from another device: {Transfer})")]
    private partial void LogRestoreStarted(bool encrypted, bool transfer);

    [LoggerMessage(Level = LogLevel.Information, Message = "Restore from backup finished after {Seconds:0} s")]
    private partial void LogRestoreFinished(double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup started")]
    private partial void LogStarted();

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup finished after {Seconds:0} s, {Files} files")]
    private partial void LogFinished(double seconds, int? files);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Backup failed with exit code {ExitCode}. Last output (redacted):\n{Output}")]
    private partial void LogFailed(int exitCode, string output);

    [LoggerMessage(Level = LogLevel.Information, Message = "Backup cancelled")]
    private partial void LogCancelled();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Backup failed")]
    private partial void LogException(Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading backup info failed")]
    private partial void LogLoadFailed(Exception ex);
}
