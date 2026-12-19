using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.App.Settings;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Core.Firmware;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

/// <summary>
/// Firmware page: versions of a model (ipsw.me) and whether Apple signs them (TSS). The model follows
/// the selected device until the user picks another one. Works for devices in Recovery/DFU too.
/// </summary>
public sealed partial class FirmwarePageViewModel : PageViewModel, IDisposable
{
    private readonly IFirmwareCatalog _firmwares;
    private readonly ISigningChecker _signing;
    private readonly ILogger<FirmwarePageViewModel> _logger;
    private readonly IFirmwareStore _store;
    private readonly AppSettings _settings;
    private readonly IDeviceManager _deviceManager;
    private readonly IDevicePowerService _power;
    private readonly IRestoreRunner _restoreRunner;
    private readonly IDeviceInfoService _info;
    private readonly IShshSaver _blobs;

    /// <summary>By IPSW URL: one state per file, kept while the user browses other models.</summary>
    private readonly Dictionary<Uri, FirmwareDownloadViewModel> _downloads = [];
    private readonly List<FirmwareItemViewModel> _all = [];
    private DeviceFirmwares? _loaded;
    private CancellationTokenSource? _loadCts;
    private bool _isActive;
    private bool _suppressFollow;
    private DeviceItemViewModel? _watchedDevice;

    public FirmwarePageViewModel(DevicesViewModel devices, IDeviceCatalog catalog, IFirmwareCatalog firmwares, ISigningChecker signing, IFirmwareStore store, AppSettings settings, IDeviceManager deviceManager, IDevicePowerService power, IRestoreRunner restoreRunner, IDeviceInfoService info, IShshSaver blobs, ILogger<FirmwarePageViewModel> logger)
    {
        Devices = devices;
        _firmwares = firmwares;
        _signing = signing;
        _logger = logger;
        _store = store;
        _settings = settings;
        _deviceManager = deviceManager;
        _power = power;
        _restoreRunner = restoreRunner;
        _info = info;
        _blobs = blobs;
        _settings.PropertyChanged += OnSettingsChanged;
        Models = BuildModelList(catalog);
        Devices.PropertyChanged += OnDevicesChanged;
        WatchSelectedDevice();
        FollowSelectedDevice();
    }

    public DevicesViewModel Devices { get; }

    /// <summary>Released iPhone, iPad and iPod models from the bundled database.</summary>
    public IReadOnlyList<ModelOption> Models { get; }

    public ObservableCollection<FirmwareItemViewModel> Versions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModel), nameof(CanUseConnected))]
    public partial ModelOption? SelectedModel { get; set; }

    /// <summary>True while the model is the selected device's (switching devices switches the model).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseConnected))]
    public partial bool FollowsDevice { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList), nameof(ShowNoSigned))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList), nameof(ShowNoSigned), nameof(HasLoadError))]
    public partial UserError? LoadError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNoSigned))]
    public partial bool ShowAll { get; set; }

    /// <summary>Set while the restore view replaces the version list (one restore at a time).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRestoring), nameof(IsBrowsing))]
    public partial RestoreViewModel? Restore { get; private set; }

    public bool IsRestoring => Restore is not null;

    partial void OnRestoreChanged(RestoreViewModel? value) => OnPropertyChanged(nameof(ShowBlobs));

    public bool IsBrowsing => Restore is null;

    public bool HasModel => SelectedModel is not null;

    /// <summary>Saved/failed per version after "Save SHSH blobs".</summary>
    public ObservableCollection<BlobRowViewModel> BlobResults { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveBlobs))]
    [NotifyCanExecuteChangedFor(nameof(SaveBlobsCommand))]
    public partial bool IsSavingBlobs { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBlobError))]
    public partial UserError? BlobError { get; private set; }

    public bool HasBlobError => BlobError is not null;

    public bool HasBlobResults => BlobResults.Count > 0;

    /// <summary>The connected device is of the shown model (blobs are per device), and it is an IMG4 device (A7+).</summary>
    public bool ShowBlobs => IsBrowsing && BlobTarget() is not null && _loaded is { ChipId: var chip } && (chip == 0 || !(chip is >= 0x8720 and <= 0x8955));

    public bool CanSaveBlobs => ShowBlobs && !IsSavingBlobs && _all.Any(i => i.IsSigned);

    private string BlobDirectory => Path.Combine(_settings.EffectiveFirmwareDirectory, "SHSH");

    public bool HasLoadError => LoadError is not null;

    public bool ShowList => HasModel && !IsLoading && LoadError is null && Versions.Count > 0;

    public bool ShowNoSigned => HasModel && !IsLoading && LoadError is null && _loaded is not null && !ShowAll && Versions.Count == 0;

    /// <summary>A device is connected but the user is looking at another model.</summary>
    public bool CanUseConnected => ConnectedModel() is { } connected && connected.Identifier != SelectedModel?.Identifier;

    public override void OnNavigatedTo()
    {
        _isActive = true;
        LoadIfNeeded();
    }

    public override void OnNavigatedFrom() => _isActive = false;

    [RelayCommand]
    private void UseConnected()
    {
        FollowsDevice = true;
        FollowSelectedDevice();
    }

    [RelayCommand]
    private Task RetryAsync()
    {
        _loaded = null;
        return LoadAsync();
    }

    partial void OnSelectedModelChanged(ModelOption? value)
    {
        if (!_suppressFollow)
        {
            // The user picked a model: keep it even when the device selection changes.
            FollowsDevice = value is not null && value.Identifier == ConnectedModel()?.Identifier;
        }

        _loaded = null;
        LoadIfNeeded();
    }

    partial void OnShowAllChanged(bool value) => ApplyFilter();

    private void OnDevicesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DevicesViewModel.Selected) or nameof(DevicesViewModel.HasDevices))
        {
            WatchSelectedDevice();
            OnSelectedDeviceUpdated();
        }
    }

    /// <summary>
    /// The model of a freshly attached device arrives a moment later (its snapshot changes, not the
    /// selection), so the selected row itself is watched too. Another device selected: follow it again.
    /// </summary>
    private void WatchSelectedDevice()
    {
        if (_watchedDevice == Devices.Selected)
        {
            return;
        }

        if (_watchedDevice is not null)
        {
            _watchedDevice.PropertyChanged -= OnSelectedDeviceChanged;
        }

        _watchedDevice = Devices.Selected;
        if (_watchedDevice is not null)
        {
            _watchedDevice.PropertyChanged += OnSelectedDeviceChanged;
            FollowsDevice = true;
        }
    }

    private void OnSelectedDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceItemViewModel.Snapshot) or null or "")
        {
            OnSelectedDeviceUpdated();
        }
    }

    private void OnSelectedDeviceUpdated()
    {
        OnPropertyChanged(nameof(CanUseConnected));
        UpdateInstallable();
        if (FollowsDevice)
        {
            FollowSelectedDevice();
        }
    }

    private void FollowSelectedDevice()
    {
        var model = ConnectedModel();
        if (model is null || model == SelectedModel)
        {
            return;
        }

        _suppressFollow = true;
        try
        {
            SelectedModel = model;
        }
        finally
        {
            _suppressFollow = false;
        }
    }

    /// <summary>The selected device's model, also in Recovery/DFU. Null while it is unknown.</summary>
    private ModelOption? ConnectedModel()
    {
        var productType = Devices.Selected?.Snapshot.ProductType;
        return productType is null ? null : Models.FirstOrDefault(m => m.Identifier == productType) ?? new ModelOption(productType, productType);
    }

    private void LoadIfNeeded()
    {
        if (_isActive && SelectedModel is not null && _loaded?.ProductType != SelectedModel.Identifier)
        {
            _ = LoadAsync();
        }
    }

    private async Task LoadAsync()
    {
        if (SelectedModel is not { } model)
        {
            return;
        }

        if (_loadCts is not null)
        {
            await _loadCts.CancelAsync().ConfigureAwait(true);
        }

        var cts = new CancellationTokenSource();
        _loadCts = cts;
        IsLoading = true;
        LoadError = null;
        foreach (var old in _all)
        {
            old.Detach();
        }

        BlobResults.Clear();
        BlobError = null;
        OnPropertyChanged(nameof(HasBlobResults));

        _all.Clear();
        Versions.Clear();
        try
        {
            var result = await _firmwares.GetFirmwaresAsync(model.Identifier, cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            _loaded = result;
            _all.AddRange(result.Firmwares.Select(f => new FirmwareItemViewModel(f, DownloadFor(f))));
            foreach (var item in _all)
            {
                item.Attach();
            }

            ApplyFilter();
            UpdateInstallable();
            var listedSigned = result.Firmwares.Count(f => f.ListedAsSigned);
            LogLoaded(model.Identifier, result.Firmwares.Count, listedSigned);
            _ = ConfirmSigningAsync(result, cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            LoadError = UserError.From(Strings.FirmwareLoadFailed, ex);
            LogLoadFailed(model.Identifier, ex);
        }
        finally
        {
            if (_loadCts == cts)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(ShowList));
                OnPropertyChanged(nameof(ShowNoSigned));
            }
        }
    }

    /// <summary>Asks Apple for every version ipsw.me lists as signed (usually one or two).</summary>
    private async Task ConfirmSigningAsync(DeviceFirmwares device, CancellationToken cancellationToken)
    {
        foreach (var item in _all.Where(i => i.Firmware.ListedAsSigned).ToList())
        {
            item.BeginCheck();
            try
            {
                var result = await _signing.CheckAsync(device, item.Firmware, cancellationToken).ConfigureAwait(true);
                item.SetResult(result);
                LogSigning(device.ProductType, item.Firmware.BuildId, result.State, result.Detail);
                OnPropertyChanged(nameof(CanSaveBlobs));
                SaveBlobsCommand.NotifyCanExecuteChanged();
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        ApplyFilter();
    }

    /// <summary>The selected device, if a restore to its model is possible (trusted, Recovery or DFU).</summary>
    private DeviceItemViewModel? InstallTarget(FirmwareVersion firmware)
        => Devices.Selected is { } device
            && device.Snapshot.ProductType == firmware.ProductType
            && device.Snapshot.State is DeviceState.Ready or DeviceState.Recovery or DeviceState.Dfu
                ? device
                : null;

    private void UpdateInstallable()
    {
        foreach (var item in _all)
        {
            item.MatchesDevice = InstallTarget(item.Firmware) is not null;
        }

        OnPropertyChanged(nameof(ShowBlobs));
        OnPropertyChanged(nameof(CanSaveBlobs));
        SaveBlobsCommand.NotifyCanExecuteChanged();
    }

    private DeviceItemViewModel? BlobTarget()
        => Devices.Selected is { } device
            && device.Snapshot.ProductType == SelectedModel?.Identifier
            && device.Snapshot.State is DeviceState.Ready or DeviceState.Recovery or DeviceState.Dfu
                ? device
                : null;

    /// <summary>Sends the device's ECID to Apple: only here, on the user's click.</summary>
    [RelayCommand(CanExecute = nameof(CanSaveBlobs))]
    private async Task SaveBlobsAsync()
    {
        if (BlobTarget() is not { } device || SelectedModel is not { } model)
        {
            return;
        }

        IsSavingBlobs = true;
        BlobError = null;
        BlobResults.Clear();
        OnPropertyChanged(nameof(HasBlobResults));
        try
        {
            var chip = device.Snapshot.Recovery is { } recovery
                ? new ChipIdentity(recovery.Ecid, recovery.ChipId, recovery.BoardId, device.Snapshot.HardwareModel)
                : await _info.ReadChipIdentityAsync(device.Udid).ConfigureAwait(true);
            foreach (var item in _all.Where(i => i.IsSigned).ToList())
            {
                var result = await _blobs.SaveAsync(chip, model.Identifier, item.Firmware, BlobDirectory).ConfigureAwait(true);
                BlobResults.Add(new BlobRowViewModel(item.VersionText, result));
                OnPropertyChanged(nameof(HasBlobResults));
                LogBlob(item.Firmware.BuildId, result.Outcome, result.Detail);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
            or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.IDeviceException)
        {
            BlobError = UserError.From(Strings.BlobsFailed, ex);
            LogBlobsFailed(ex);
        }
        finally
        {
            IsSavingBlobs = false;
        }
    }

    [RelayCommand]
    private void OpenBlobFolder()
    {
        try
        {
            Directory.CreateDirectory(BlobDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = BlobDirectory, UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            LogBlobsFailed(ex);
        }
    }

    [RelayCommand]
    private void Install(FirmwareItemViewModel item)
    {
        if (Restore is not null || item.Download.FilePath is not { } path || InstallTarget(item.Firmware) is not { } device)
        {
            return;
        }

        Restore = new RestoreViewModel(device, item.Firmware, path, _deviceManager, _power, _restoreRunner, _logger, () => Restore = null);
    }

    private void ApplyFilter()
    {
        Versions.Clear();
        foreach (var item in _all.Where(i => ShowAll || i.IsSignedOrPending))
        {
            Versions.Add(item);
        }

        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowNoSigned));
    }

    private static List<ModelOption> BuildModelList(IDeviceCatalog catalog)
    {
        static int Family(string id) => id.StartsWith("iPhone", StringComparison.Ordinal) ? 0
            : id.StartsWith("iPad", StringComparison.Ordinal) ? 1
            : id.StartsWith("iPod", StringComparison.Ordinal) ? 2
            : 3;

        return
        [
            .. catalog.All
                .Where(m => m.Year is not null && Family(m.Identifier) < 3)
                .OrderBy(m => Family(m.Identifier))
                .ThenByDescending(m => m.Year)
                .ThenBy(m => m.Name, StringComparer.CurrentCulture)
                .Select(m => new ModelOption(m.Identifier, $"{m.Name} · {m.Identifier}")),
        ];
    }

    private FirmwareDownloadViewModel DownloadFor(FirmwareVersion firmware)
    {
        if (_downloads.TryGetValue(firmware.Url, out var download))
        {
            download.Refresh();
            return download;
        }

        // Same file for another model of the family: share the state, keep this model's metadata.
        download = new FirmwareDownloadViewModel(firmware, _store, _logger);
        _downloads[firmware.Url] = download;
        return download;
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.EffectiveFirmwareDirectory))
        {
            foreach (var download in _downloads.Values)
            {
                download.Refresh();
            }
        }
    }

    public void Dispose()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        foreach (var download in _downloads.Values)
        {
            download.Dispose();
        }

        Devices.PropertyChanged -= OnDevicesChanged;
        if (_watchedDevice is not null)
        {
            _watchedDevice.PropertyChanged -= OnSelectedDeviceChanged;
        }

        _loadCts?.Cancel();
        _loadCts?.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Firmware list {ProductType}: {Count} builds, {Signed} listed as signed")]
    private partial void LogLoaded(string productType, int count, int signed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Firmware list {ProductType} failed")]
    private partial void LogLoadFailed(string productType, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "SHSH {BuildId}: {Outcome} {Detail}")]
    private partial void LogBlob(string buildId, BlobOutcome outcome, string? detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Saving SHSH blobs failed")]
    private partial void LogBlobsFailed(Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Signing {ProductType} {BuildId}: {State} {Detail}")]
    private partial void LogSigning(string productType, string buildId, SigningState state, string? detail);
}

/// <summary>One line of the SHSH result list.</summary>
public sealed class BlobRowViewModel(string version, BlobResult result)
{
    public string Version { get; } = version;

    public bool IsSaved => result.Outcome == BlobOutcome.Saved;

    public string StatusText => result.Outcome switch
    {
        BlobOutcome.Saved => Strings.BlobSaved,
        BlobOutcome.NotSigned => Strings.BlobNotSigned,
        BlobOutcome.NotSupported => Strings.BlobNotSupported,
        _ => Strings.BlobFailed,
    };

    public string? Detail { get; } = result.Outcome == BlobOutcome.Saved ? System.IO.Path.GetFileName(result.Path) : result.Detail;
}

/// <summary>Entry of the model picker.</summary>
public sealed record ModelOption(string Identifier, string Display)
{
    public override string ToString() => Display;
}

/// <summary>One row of the version list.</summary>
public sealed partial class FirmwareItemViewModel(FirmwareVersion firmware, FirmwareDownloadViewModel download) : ViewModelBase
{
    private static readonly CompositeFormat s_versionFormat = CompositeFormat.Parse(Strings.FirmwareVersionFormat);
    private static readonly CompositeFormat s_releasedFormat = CompositeFormat.Parse(Strings.FirmwareReleasedFormat);
    private static readonly CompositeFormat s_sizeFormat = CompositeFormat.Parse(Strings.FirmwareSizeFormat);

    public FirmwareVersion Firmware { get; } = firmware;

    public FirmwareDownloadViewModel Download { get; } = download;

    /// <summary>The selected device is of this model and can be restored (set by the page).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstall))]
    public partial bool MatchesDevice { get; set; }

    /// <summary>Downloaded, confirmed signed by Apple, and the right device is connected.</summary>
    public bool CanInstall => MatchesDevice && IsSigned && Download.IsDownloaded;

    /// <summary>The download state outlives this row (it is shared per file); <see cref="Detach"/> when the list is rebuilt.</summary>
    internal void Attach() => Download.PropertyChanged += OnDownloadChanged;

    internal void Detach() => Download.PropertyChanged -= OnDownloadChanged;

    private void OnDownloadChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FirmwareDownloadViewModel.IsDownloaded))
        {
            OnPropertyChanged(nameof(CanInstall));
        }
    }

    public string VersionText => string.Format(CultureInfo.CurrentCulture, s_versionFormat, Firmware.Version, Firmware.BuildId);

    public string DetailText
    {
        get
        {
            var size = string.Format(CultureInfo.CurrentCulture, s_sizeFormat, (Firmware.Size / 1_000_000_000.0).ToString("0.0", CultureInfo.CurrentCulture));
            return Firmware.ReleaseDate is { } date
                ? string.Format(CultureInfo.CurrentCulture, s_releasedFormat, date.LocalDateTime) + " · " + size
                : size;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsSigned), nameof(IsNotSigned), nameof(IsUnconfirmed), nameof(HasStatusHint), nameof(StatusHint), nameof(IsSignedOrPending), nameof(CanInstall))]
    public partial SigningResult? Result { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsChecking))]
    public partial bool Checking { get; private set; }

    public bool IsChecking => Checking;

    /// <summary>Confirmed by Apple.</summary>
    public bool IsSigned => Result?.State == SigningState.ConfirmedSigned;

    /// <summary>Not listed as signed, or Apple refused.</summary>
    public bool IsNotSigned => !Checking && (Result?.State == SigningState.ConfirmedNotSigned || (Result is null && !Firmware.ListedAsSigned));

    /// <summary>ipsw.me says signed, Apple could not be asked.</summary>
    public bool IsUnconfirmed => Result?.State == SigningState.Unknown;

    /// <summary>Shown in the default (signed only) view: everything that may be installable.</summary>
    public bool IsSignedOrPending => Firmware.ListedAsSigned && Result?.State != SigningState.ConfirmedNotSigned;

    public string StatusText => Checking ? Strings.FirmwareStatusChecking : Result?.State switch
    {
        SigningState.ConfirmedSigned => Strings.FirmwareStatusSigned,
        SigningState.Unknown => Strings.FirmwareStatusUnconfirmed,
        _ when Firmware.ListedAsSigned && Result is null => Strings.FirmwareStatusChecking,
        _ => Strings.FirmwareStatusNotSigned,
    };

    public string? StatusHint => IsUnconfirmed ? Strings.FirmwareStatusUnconfirmedHint : null;

    public bool HasStatusHint => StatusHint is not null;

    internal void BeginCheck() => Checking = true;

    internal void SetResult(SigningResult result)
    {
        Checking = false;
        Result = result;
    }
}
