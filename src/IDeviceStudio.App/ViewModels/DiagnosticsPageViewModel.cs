using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Core.Diagnostics;
using Microsoft.Extensions.Logging;

using IDeviceStudio.App.Settings;

namespace IDeviceStudio.App.ViewModels;

/// <summary>Diagnostics page: crash reports of the selected device.</summary>
public sealed partial class DiagnosticsPageViewModel : PageViewModel, IDisposable
{
    private readonly ICrashReportService _crashes;
    private readonly IDeviceCatalog _catalog;
    private readonly ILogger<DiagnosticsPageViewModel> _logger;
    private readonly List<CrashReportItemViewModel> _all = [];
    private DeviceItemViewModel? _device;
    private string? _loadedUdid;
    private bool _isActive;
    private CancellationTokenSource? _loadCts;

    public DiagnosticsPageViewModel(DevicesViewModel devices, ICrashReportService crashes, ISyslogService syslog, IDeviceCatalog catalog, AppSettings settings, ILogger<DiagnosticsPageViewModel> logger)
    {
        Devices = devices;
        _crashes = crashes;
        _catalog = catalog;
        _logger = logger;
        Log = new LiveLogViewModel(devices, syslog, settings, logger);
        Devices.PropertyChanged += OnDevicesChanged;
        Attach(Devices.Selected);
    }

    public DevicesViewModel Devices { get; }

    public DeviceItemViewModel? Device => _device;

    public ObservableCollection<CrashReportItemViewModel> Reports { get; } = [];

    /// <summary>Set by the view: asks the user for a target folder.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList), nameof(ShowEmpty), nameof(CanAct))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList), nameof(ShowEmpty), nameof(HasLoadError))]
    public partial UserError? LoadError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanAct))]
    public partial bool IsBusy { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    /// <summary>Export or delete failed; shown where <see cref="Message"/> would be.</summary>
    [ObservableProperty]
    public partial UserError? ActionError { get; private set; }

    /// <summary>The selected report couldn't be read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasViewError))]
    public partial UserError? ViewError { get; private set; }

    public bool HasViewError => ViewError is not null;

    [ObservableProperty]
    public partial string? LastExportFolder { get; private set; }

    [ObservableProperty]
    public partial bool ShowSystemLogs { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewing))]
    public partial CrashReportItemViewModel? Viewing { get; private set; }

    [ObservableProperty]
    public partial string? ViewText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnalysis))]
    public partial CrashAnalysisViewModel? Analysis { get; private set; }

    public bool HasAnalysis => Analysis is not null;

    public bool HasDevice => _device is not null;

    public string SubtitleText => _device is null
        ? string.Empty
        : string.Format(CultureInfo.CurrentCulture, DiagnosticsFormats.DiagnosticsSubtitleFormat, _device.Title);

    /// <summary>A device is there but cannot be read (not trusted, restarting …): the device page explains why.</summary>
    public bool DeviceNotReady => _device is { IsOk: false };

    public bool DeviceReady => _device is { IsOk: true };

    public bool ShowList => DeviceReady && !IsLoading && LoadError is null && Reports.Count > 0 && !IsViewing;

    public bool ShowEmpty => DeviceReady && !IsLoading && LoadError is null && Reports.Count == 0 && _loadedUdid is not null && !IsViewing;

    public bool HasLoadError => DeviceReady && LoadError is not null;

    public bool IsViewing => Viewing is not null;

    public LiveLogViewModel Log { get; }

    /// <summary>0 = crash reports, 1 = live log (TabStrip index).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCrashSection), nameof(IsLogSection))]
    public partial int Section { get; set; }

    public bool IsCrashSection => Section == 0;

    public bool IsLogSection => Section == 1;

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    public bool CanAct => DeviceReady && !IsLoading && !IsBusy;

    public int SelectedCount => _all.Count(r => r.IsSelected && r.IsVisible);

    public bool HasSelection => SelectedCount > 0;

    public string ExportText => HasSelection
        ? string.Format(CultureInfo.CurrentCulture, DiagnosticsFormats.CrashExportSelectedFormat, SelectedCount)
        : Strings.CrashExportAll;

    public string SummaryText
    {
        get
        {
            var problems = _all.Count(r => r.Report.IsProblem);
            var other = _all.Count - problems;
            return ShowSystemLogs || other == 0
                ? string.Format(CultureInfo.CurrentCulture, DiagnosticsFormats.CrashSummaryFormat, Reports.Count)
                : string.Format(CultureInfo.CurrentCulture, DiagnosticsFormats.CrashSummaryHiddenFormat, Reports.Count, other);
        }
    }

    public override void OnNavigatedTo()
    {
        _isActive = true;
        Log.SetActive(IsLogSection);
        LoadIfNeeded();
    }

    public override void OnNavigatedFrom()
    {
        _isActive = false;
        Log.SetActive(false);
    }

    partial void OnSectionChanged(int value) => Log.SetActive(_isActive && IsLogSection);

    public void Dispose()
    {
        Log.Dispose();
        Devices.PropertyChanged -= OnDevicesChanged;
        Attach(null);
        _loadCts?.Cancel();
        _loadCts?.Dispose();
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    [RelayCommand]
    private async Task ViewAsync(CrashReportItemViewModel? item)
    {
        if (item is null || _device is null)
        {
            return;
        }

        Viewing = item;
        Analysis = null;
        ViewError = null;
        ViewText = Strings.CrashViewLoading;
        try
        {
            var content = await _crashes.ReadAsync(_device.Udid, item.Report).ConfigureAwait(true);
            if (Viewing != item)
            {
                return; // Closed or another report opened meanwhile.
            }

            ViewText = content.Text;
            Analysis = content.Analysis is { } analysis ? new CrashAnalysisViewModel(analysis, _catalog) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Reading a crash report failed");
            ViewText = null;
            ViewError = UserError.From(Strings.CrashViewFailed, ex);
        }
    }

    [RelayCommand]
    private void CloseViewer()
    {
        Viewing = null;
        ViewText = null;
        Analysis = null;
        RaiseListState();
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ExportAsync()
    {
        var device = _device;
        if (device is null || PickFolder is null || !CanAct)
        {
            return;
        }

        var reports = HasSelection
            ? _all.Where(r => r.IsSelected && r.IsVisible).Select(r => r.Report).ToList()
            : Reports.Select(r => r.Report).ToList();
        if (reports.Count == 0)
        {
            return;
        }

        var folder = await PickFolder().ConfigureAwait(true);
        if (string.IsNullOrEmpty(folder))
        {
            return;
        }

        IsBusy = true;
        ActionError = null;
        Message = Strings.CrashExporting;
        LastExportFolder = null;
        try
        {
            var count = await _crashes.ExportAsync(device.Udid, reports, folder).ConfigureAwait(true);
            Message = string.Format(CultureInfo.CurrentCulture, DiagnosticsFormats.CrashExportedFormat, count, folder);
            LastExportFolder = folder;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Exporting crash reports failed");
            Message = null;
            ActionError = UserError.From(Strings.CrashExportFailed, ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Called by the view after the user confirmed in the flyout.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task DeleteSelectedAsync()
    {
        var device = _device;
        var selected = _all.Where(r => r.IsSelected && r.IsVisible).ToList();
        if (device is null || selected.Count == 0 || !CanAct)
        {
            return;
        }

        IsBusy = true;
        Message = null;
        ActionError = null;
        LastExportFolder = null;
        try
        {
            await _crashes.DeleteAsync(device.Udid, selected.Select(r => r.Report).ToList()).ConfigureAwait(true);
            Message = string.Format(CultureInfo.CurrentCulture, DiagnosticsFormats.CrashDeletedFormat, selected.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Deleting crash reports failed");
            Message = null;
            ActionError = UserError.From(Strings.CrashDeleteFailed, ex);
        }
        finally
        {
            IsBusy = false;
        }

        // Re-read: shows exactly what is left on the device.
        await LoadAsync(keepMessage: true).ConfigureAwait(true);
    }

    [RelayCommand]
    private void OpenExportFolder()
    {
        if (LastExportFolder is { } folder && Directory.Exists(folder))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = folder, UseShellExecute = true })?.Dispose();
        }
    }

    partial void OnShowSystemLogsChanged(bool value) => ApplyFilter();

    private void OnDevicesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DevicesViewModel.Selected))
        {
            Attach(Devices.Selected);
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

        _device = device;
        if (_device is not null)
        {
            _device.PropertyChanged += OnDeviceChanged;
        }

        Clear();
        RaiseDeviceState();
        LoadIfNeeded();
    }

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(DeviceItemViewModel.IsOk))
        {
            if (_device is { IsOk: false })
            {
                Clear(); // Gone, restarting or no longer trusted: old data would be misleading.
            }

            RaiseDeviceState();
            LoadIfNeeded();
        }
    }

    private void LoadIfNeeded()
    {
        if (_isActive && _device is { IsOk: true } device && _loadedUdid != device.Udid && !IsLoading && LoadError is null)
        {
            _ = LoadAsync();
        }
    }

    private async Task LoadAsync(bool keepMessage = false)
    {
        var device = _device;
        if (device is not { IsOk: true })
        {
            return;
        }

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = _loadCts = new CancellationTokenSource();

        IsLoading = true;
        LoadError = null;
        if (!keepMessage)
        {
            Message = null;
        ActionError = null;
            LastExportFolder = null;
        }

        try
        {
            var reports = await _crashes.ListAsync(device.Udid, cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested || _device != device)
            {
                return;
            }

            UnhookItems();
            _all.Clear();
            foreach (var report in reports)
            {
                var item = new CrashReportItemViewModel(report);
                item.PropertyChanged += OnItemChanged;
                _all.Add(item);
            }

            _loadedUdid = device.Udid;
            ApplyFilter();
            _ = UpdateHealthAsync(device, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Listing crash reports failed");
            if (_device == device)
            {
                LoadError = UserError.From(Strings.CrashLoadFailed, ex);
            }
        }
        finally
        {
            if (_loadCts == cts)
            {
                IsLoading = false;
            }
        }
    }

    private void ApplyFilter()
    {
        Reports.Clear();
        foreach (var item in _all)
        {
            item.IsVisible = ShowSystemLogs || item.Report.IsProblem;
            if (item.IsVisible)
            {
                Reports.Add(item);
            }
        }

        RaiseListState();
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CrashReportItemViewModel.IsSelected))
        {
            RaiseSelection();
        }
    }

    private void Clear()
    {
        _loadCts?.Cancel();
        UnhookItems();
        _all.Clear();
        Reports.Clear();
        _loadedUdid = null;
        ResetHealth();
        IsLoading = false;
        LoadError = null;
        Message = null;
        ActionError = null;
        LastExportFolder = null;
        Viewing = null;
        ViewText = null;
        Analysis = null;
        RaiseListState();
    }

    private void UnhookItems()
    {
        foreach (var item in _all)
        {
            item.PropertyChanged -= OnItemChanged;
        }
    }

    private void RaiseDeviceState()
    {
        OnPropertyChanged(nameof(Device));
        OnPropertyChanged(nameof(HasDevice));
        OnPropertyChanged(nameof(SubtitleText));
        OnPropertyChanged(nameof(DeviceNotReady));
        OnPropertyChanged(nameof(DeviceReady));
        OnPropertyChanged(nameof(CanAct));
        RaiseListState();
    }

    private void RaiseListState()
    {
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(HasLoadError));
        OnPropertyChanged(nameof(SummaryText));
        RaiseSelection();
    }

    private void RaiseSelection()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(ExportText));
    }
}

/// <summary>One row in the crash report list.</summary>
public sealed partial class CrashReportItemViewModel(CrashReport report) : ViewModelBase
{
    public CrashReport Report { get; } = report;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>Hidden rows (filter) never count as selected.</summary>
    public bool IsVisible { get; set; } = true;

    public string Process => Report.Process;

    public string FileName => Report.FileName;

    public string KindText => Report.Kind switch
    {
        CrashReportKind.AppCrash => Strings.CrashKindApp,
        CrashReportKind.KernelPanic => Strings.CrashKindPanic,
        CrashReportKind.Memory => Strings.CrashKindMemory,
        CrashReportKind.Resource => Strings.CrashKindResource,
        _ => Strings.CrashKindOther,
    };

    /// <summary>Crashes and panics are red, limits orange, system logs gray.</summary>
    public bool IsError => Report.Kind is CrashReportKind.AppCrash or CrashReportKind.KernelPanic;

    public bool IsAttention => Report.Kind is CrashReportKind.Memory or CrashReportKind.Resource;

    public string TimeText => Report.Time is { } time
        ? time.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
        : string.Empty;

    public string SizeText => FormatSize(Report.Size);

    public string AccessibleName => $"{KindText}, {Process}, {TimeText}";

    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => string.Format(CultureInfo.CurrentCulture, DiagnosticsFormats.SizeBytesFormat, bytes),
        < 1024 * 1024 => string.Format(CultureInfo.CurrentCulture, DiagnosticsFormats.SizeKilobytesFormat, Math.Max(1, (int)Math.Round(bytes / 1024.0))),
        _ => string.Format(CultureInfo.CurrentCulture, DiagnosticsFormats.SizeMegabytesFormat, bytes / (1024.0 * 1024.0)),
    };
}

/// <summary>Parsed once (CA1863).</summary>
internal static class DiagnosticsFormats
{
    internal static readonly CompositeFormat CrashDeletedFormat = CompositeFormat.Parse(Strings.CrashDeletedFormat);
    internal static readonly CompositeFormat CrashExportSelectedFormat = CompositeFormat.Parse(Strings.CrashExportSelectedFormat);
    internal static readonly CompositeFormat CrashExportedFormat = CompositeFormat.Parse(Strings.CrashExportedFormat);
    internal static readonly CompositeFormat CrashSummaryFormat = CompositeFormat.Parse(Strings.CrashSummaryFormat);
    internal static readonly CompositeFormat CrashSummaryHiddenFormat = CompositeFormat.Parse(Strings.CrashSummaryHiddenFormat);
    internal static readonly CompositeFormat DiagnosticsSubtitleFormat = CompositeFormat.Parse(Strings.DiagnosticsSubtitleFormat);
    internal static readonly CompositeFormat SizeBytesFormat = CompositeFormat.Parse(Strings.SizeBytesFormat);
    internal static readonly CompositeFormat SizeKilobytesFormat = CompositeFormat.Parse(Strings.SizeKilobytesFormat);
    internal static readonly CompositeFormat SizeMegabytesFormat = CompositeFormat.Parse(Strings.SizeMegabytesFormat);
}
