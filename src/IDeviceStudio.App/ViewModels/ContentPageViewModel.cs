using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Apps;
using IDeviceStudio.Core.Media;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

/// <summary>One installed app.</summary>
public sealed partial class AppRowViewModel(InstalledApp app) : ObservableObject
{
    private static readonly CompositeFormat s_detailFormat = CompositeFormat.Parse(Strings.AppsSizeDetailFormat);

    public InstalledApp App { get; } = app;

    public string Name => App.Name;

    public string Subtitle => App.Version is { } version ? version : string.Empty;

    public string SizeText => App.TotalSize is { } total ? FirmwareDownloadViewModel.FormatBytes(total) : "–";

    public string SizeDetail => App.AppSize is { } appSize && App.DataSize is { } data
        ? string.Format(CultureInfo.CurrentCulture, s_detailFormat, FirmwareDownloadViewModel.FormatBytes(appSize), FirmwareDownloadViewModel.FormatBytes(data))
        : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    public partial Bitmap? Icon { get; set; }

    public bool HasIcon => Icon is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    public partial bool IsConfirmingRemove { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    public partial bool IsRemoving { get; set; }

    public bool ShowActions => !IsConfirmingRemove && !IsRemoving;
}

/// <summary>
/// "Content" page. Apps: list with icon and size, uninstall, install an IPA. App names are shown, never logged.
/// </summary>
public sealed partial class ContentPageViewModel : PageViewModel
{
    private static readonly CompositeFormat s_summaryFormat = CompositeFormat.Parse(Strings.AppsSummaryFormat);

    private readonly IAppService _apps;
    private readonly ILogger<ContentPageViewModel> _logger;
    private readonly List<AppRowViewModel> _all = [];
    private DeviceItemViewModel? _watched;
    private int _loadVersion;
    private string? _loadedUdid;

    public ContentPageViewModel(DevicesViewModel devices, IAppService apps, IPhotoService photos, IFileService files, ILogger<ContentPageViewModel> logger)
    {
        Devices = devices;
        _apps = apps;
        _logger = logger;
        Photos = new PhotosViewModel(photos, logger);
        Files = new FilesViewModel(files, apps, logger);
        devices.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DevicesViewModel.Selected))
            {
                Watch(devices.Selected);
                Photos.Reset();
                Files.Reset();
                _ = LoadAsync();
                ShowPhotosIfActive();
            }
        };
        Watch(devices.Selected);
    }

    public DevicesViewModel Devices { get; }

    public PhotosViewModel Photos { get; }

    public FilesViewModel Files { get; }

    /// <summary>0 apps, 1 photos, 2 files.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppsSection), nameof(IsPhotosSection), nameof(ShowAppsSection), nameof(ShowPhotosSection), nameof(ShowFilesSection))]
    public partial int Section { get; set; }

    public bool IsAppsSection => Section == 0;

    public bool IsPhotosSection => Section == 1;

    public bool ShowAppsSection => IsReady && IsAppsSection;

    public bool ShowPhotosSection => IsReady && IsPhotosSection;

    public bool ShowFilesSection => IsReady && Section == 2;

    partial void OnSectionChanged(int value) => ShowPhotosIfActive();

    private void ShowPhotosIfActive()
    {
        if (Device is { IsOk: true } device)
        {
            if (IsPhotosSection)
            {
                _ = Photos.ShowAsync(device.Udid);
            }
            else if (Section == 2)
            {
                _ = Files.ShowAsync(device.Udid);
            }
        }
    }

    /// <summary>Set by the view: asks for an .ipa file.</summary>
    public Func<Task<string?>>? PickIpa { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDevice), nameof(DeviceTitle), nameof(IsReady), nameof(NeedsTrust), nameof(ShowAppsSection), nameof(ShowPhotosSection), nameof(ShowFilesSection))]
    public partial DeviceItemViewModel? Device { get; private set; }

    public bool HasDevice => Device is not null;

    public string DeviceTitle => Device?.Title ?? string.Empty;

    public bool IsReady => Device is { IsOk: true };

    public bool NeedsTrust => Device is { IsOk: false };

    public ObservableCollection<AppRowViewModel> Apps { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    public partial string? SummaryText { get; private set; }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    public bool ShowList => IsReady && !IsLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    // ---- Install ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalling))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial string? InstallText { get; private set; }

    public bool IsInstalling => InstallText is not null;

    [ObservableProperty]
    public partial double InstallPercent { get; private set; }

    [ObservableProperty]
    public partial bool InstallIndeterminate { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    // ---- Stuck installs ("Delete Invalid Icons") ----

    public ObservableCollection<StuckInstall> Stuck { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveStuckCommand))]
    public partial bool HasStuck { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RemoveStuckCommand))]
    public partial bool IsRemovingStuck { get; private set; }

    private bool CanRemoveStuck => HasStuck && !IsRemovingStuck;

    [RelayCommand(CanExecute = nameof(CanRemoveStuck))]
    private async Task RemoveStuckAsync()
    {
        if (Device is not { IsOk: true } device)
        {
            return;
        }

        IsRemovingStuck = true;
        Error = null;
        Message = null;
        var removed = 0;
        try
        {
            foreach (var item in Stuck.ToList())
            {
                await _apps.UninstallAsync(device.Udid, item.Identifier).ConfigureAwait(true);
                Stuck.Remove(item);
                removed++;
            }

            Message = Strings.AppsStuckRemoved;
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.InstProxyException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
        {
            Error = UserError.From(Strings.AppsStuckRemoveFailed, ex);
            LogRemoveFailed(ex);
        }
        finally
        {
            LogStuckRemoved(removed);
            HasStuck = Stuck.Count > 0;
            IsRemovingStuck = false;
        }
    }

    private async Task FindStuckAsync(string udid, int version)
    {
        try
        {
            var stuck = await _apps.FindStuckInstallsAsync(udid).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            Stuck.Clear();
            foreach (var item in stuck)
            {
                Stuck.Add(item);
            }

            HasStuck = Stuck.Count > 0;
            if (HasStuck)
            {
                LogStuckFound(Stuck.Count);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.InstProxyException or IDeviceStudio.Native.SbServicesException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
        {
            LogIconsFailed(ex);
        }
    }

    public override void OnNavigatedTo()
    {
        if (IsReady && _loadedUdid != Device?.Udid)
        {
            _ = LoadAsync();
        }

        ShowPhotosIfActive();
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        var device = Device;
        _all.Clear();
        Apps.Clear();
        Stuck.Clear();
        HasStuck = false;
        SummaryText = null;
        Error = null;
        Message = null;
        _loadedUdid = null;
        if (device is not { IsOk: true })
        {
            return;
        }

        IsLoading = true;
        try
        {
            var apps = await _apps.ListAsync(device.Udid).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            _loadedUdid = device.Udid;
            _all.AddRange(apps.Select(a => new AppRowViewModel(a)));
            SummaryText = string.Format(CultureInfo.CurrentCulture, s_summaryFormat, apps.Count, FirmwareDownloadViewModel.FormatBytes(apps.Sum(a => a.TotalSize ?? 0)));
            ApplyFilter();
            IsLoading = false;
            await LoadIconsAsync(device.Udid, version).ConfigureAwait(true);
            await FindStuckAsync(device.Udid, version).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.InstProxyException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
        {
            if (version == _loadVersion)
            {
                Error = UserError.From(Strings.AppsLoadFailed, ex);
                LogLoadFailed(ex);
            }
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
            }
        }
    }

    private async Task LoadIconsAsync(string udid, int version)
    {
        try
        {
            var icons = await _apps.GetIconsAsync(udid, [.. _all.Select(a => a.App.BundleId)]).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            foreach (var row in _all)
            {
                if (icons.TryGetValue(row.App.BundleId, out var png))
                {
                    try
                    {
                        using var stream = new MemoryStream(png);
                        row.Icon = new Bitmap(stream);
                    }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or NotSupportedException)
                    {
                        // An icon the decoder does not take: the row keeps its placeholder.
                    }
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.SbServicesException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
        {
            // Icons are decoration; the list stays usable.
            LogIconsFailed(ex);
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var term = SearchText.Trim();
        Apps.Clear();
        foreach (var row in _all)
        {
            if (term.Length == 0 || row.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) || row.App.BundleId.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                Apps.Add(row);
            }
        }
    }

    // ---- Uninstall ----

    [RelayCommand]
    private void AskRemove(AppRowViewModel? row)
    {
        foreach (var other in _all)
        {
            other.IsConfirmingRemove = ReferenceEquals(other, row);
        }
    }

    [RelayCommand]
    private static void CancelRemove(AppRowViewModel? row)
    {
        if (row is not null)
        {
            row.IsConfirmingRemove = false;
        }
    }

    [RelayCommand]
    private async Task RemoveAsync(AppRowViewModel? row)
    {
        if (row is null || Device is not { IsOk: true } device)
        {
            return;
        }

        row.IsConfirmingRemove = false;
        row.IsRemoving = true;
        Error = null;
        Message = null;
        try
        {
            await _apps.UninstallAsync(device.Udid, row.App.BundleId).ConfigureAwait(true);
            _all.Remove(row);
            Apps.Remove(row);
            SummaryText = string.Format(CultureInfo.CurrentCulture, s_summaryFormat, _all.Count, FirmwareDownloadViewModel.FormatBytes(_all.Sum(a => a.App.TotalSize ?? 0)));
            LogRemoved();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.InstProxyException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
        {
            Error = UserError.From(Strings.AppsRemoveFailed, ex);
            LogRemoveFailed(ex);
        }
        finally
        {
            row.IsRemoving = false;
        }
    }

    // ---- Install ----

    private bool CanInstall => !IsInstalling;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (Device is not { IsOk: true } device || PickIpa is null || await PickIpa().ConfigureAwait(true) is not { } path)
        {
            return;
        }

        Error = null;
        Message = null;
        InstallPercent = 0;
        InstallIndeterminate = false;
        InstallText = Strings.AppsUploading;
        var progress = new Progress<AppInstallProgress>(p =>
        {
            if (p.Phase == AppInstallPhase.Uploading)
            {
                InstallText = Strings.AppsUploading;
                InstallIndeterminate = p.Fraction is null;
                InstallPercent = (p.Fraction ?? 0) * 100;
            }
            else
            {
                InstallText = Strings.AppsInstalling;
                InstallIndeterminate = p.Fraction is null;
                InstallPercent = (p.Fraction ?? 0) * 100;
            }
        });
        try
        {
            await _apps.InstallAsync(device.Udid, path, progress).ConfigureAwait(true);
            Message = Strings.AppsInstalled;
            LogInstalled();
        }
        catch (IDeviceStudio.Native.InstProxyException ex)
        {
            Error = new UserError(Strings.AppsInstallFailed, Strings.AppsInstallRejectedHint, ex.DeviceDescription is { } reason ? $"{ex.DeviceError}: {reason}" : ex.Message);
            LogInstallRejected(ex.DeviceError, ex.DeviceDescription);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.AfcException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
        {
            Error = UserError.From(Strings.AppsInstallFailed, ex);
            LogInstallFailed(ex);
        }
        finally
        {
            InstallText = null;
        }

        if (Message is not null)
        {
            await LoadAsync().ConfigureAwait(true);
            Message = Strings.AppsInstalled;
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
            var wasReady = _loadedUdid is not null;
            OnPropertyChanged(nameof(IsReady));
            OnPropertyChanged(nameof(NeedsTrust));
            OnPropertyChanged(nameof(ShowList));
            OnPropertyChanged(nameof(ShowAppsSection));
            OnPropertyChanged(nameof(ShowPhotosSection));
            OnPropertyChanged(nameof(ShowFilesSection));
            if (IsReady != wasReady)
            {
                _ = LoadAsync();
                if (IsReady)
                {
                    ShowPhotosIfActive();
                }
                else
                {
                    Photos.Reset();
                    Files.Reset();
                }
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Listing apps failed")]
    private partial void LogLoadFailed(Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "App icons not loaded")]
    private partial void LogIconsFailed(Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stuck installs found: {Count}")]
    private partial void LogStuckFound(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stuck installs removed: {Count}")]
    private partial void LogStuckRemoved(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "App uninstalled")]
    private partial void LogRemoved();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Uninstalling an app failed")]
    private partial void LogRemoveFailed(Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "App installed from an IPA")]
    private partial void LogInstalled();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Installing an IPA failed")]
    private partial void LogInstallFailed(Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Installing an IPA failed: the device answered {DeviceError}: {Reason}")]
    private partial void LogInstallRejected(string? deviceError, string? reason);
}
