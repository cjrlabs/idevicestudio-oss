using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Maintenance;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

/// <summary>One device that is not activated yet.</summary>
public sealed partial class ActivationRowViewModel(DeviceItemViewModel device) : ObservableObject
{
    public DeviceItemViewModel Device { get; } = device;

    public string Title => Device.Title;

    public string Subtitle => Device.Subtitle;

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? Status { get; set; }

    public bool HasStatus => Status is not null;

    [ObservableProperty]
    public partial bool Failed { get; set; }
}

/// <summary>
/// "Activate devices" on the Tools page: activates freshly erased or restored devices with Apple's server, one or
/// many at once. Activation Lock is never bypassed: locked devices are reported and set up on the device.
/// </summary>
public sealed partial class ActivationViewModel : ObservableObject
{
    private const string Unactivated = "Unactivated";

    private static readonly CompositeFormat s_buttonFormat = CompositeFormat.Parse(Strings.ActivationButtonFormat);

    private readonly DevicesViewModel _devices;
    private readonly IActivationService _service;
    private readonly ILogger _logger;

    public ActivationViewModel(DevicesViewModel devices, IActivationService service, ILogger logger)
    {
        _devices = devices;
        _service = service;
        _logger = logger;
        devices.Items.CollectionChanged += OnItemsChanged;
        foreach (var item in devices.Items)
        {
            item.PropertyChanged += OnDeviceChanged;
        }

        Sync();
    }

    public ObservableCollection<ActivationRowViewModel> Rows { get; } = [];

    public bool HasRows => Rows.Count > 0;

    public int SelectedCount => Rows.Count(r => r.IsSelected);

    public string ActivateButtonText => string.Format(CultureInfo.CurrentCulture, s_buttonFormat, SelectedCount);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ActivateCommand))]
    public partial bool IsActivating { get; private set; }

    private bool CanActivate => !IsActivating && SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(CanActivate))]
    private async Task ActivateAsync()
    {
        var selected = Rows.Where(r => r.IsSelected).ToList();
        IsActivating = true;
        var activated = 0;
        try
        {
            // In parallel: each activation mostly waits for Apple's server.
            await Task.WhenAll(selected.Select(async row =>
            {
                row.Failed = false;
                row.Status = Strings.ActivationRowRunning;
                try
                {
                    var result = await _service.ActivateAsync(row.Device.Udid).ConfigureAwait(true);
                    LogResult(_logger, result.Outcome, result.Detail);
                    row.Failed = result.Outcome != ActivationOutcome.Activated;
                    row.Status = result.Outcome switch
                    {
                        ActivationOutcome.Activated => Strings.ActivationRowDone,
                        ActivationOutcome.NeedsInput => Strings.ActivationRowLocked,
                        _ => Strings.ActivationRowFailed,
                    };
                    if (result.Outcome == ActivationOutcome.Activated)
                    {
                        Interlocked.Increment(ref activated);
                        row.IsSelected = false;
                        await _devices.RefreshDetailsCommand.ExecuteAsync(row.Device).ConfigureAwait(true);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
                {
                    LogFailed(_logger, ex);
                    row.Failed = true;
                    row.Status = UserError.From(Strings.ActivationRowFailed, ex).Message;
                }
            })).ConfigureAwait(true);
        }
        finally
        {
            IsActivating = false;
            Notify();
        }
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var item in e.OldItems?.OfType<DeviceItemViewModel>() ?? [])
        {
            item.PropertyChanged -= OnDeviceChanged;
        }

        foreach (var item in e.NewItems?.OfType<DeviceItemViewModel>() ?? [])
        {
            item.PropertyChanged += OnDeviceChanged;
        }

        Sync();
    }

    private void OnDeviceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceItemViewModel.Snapshot) or nameof(DeviceItemViewModel.Details) or "")
        {
            Sync();
        }
    }

    /// <summary>Rows = devices in normal mode that report "Unactivated"; finished rows stay until the device leaves.</summary>
    private void Sync()
    {
        if (IsActivating)
        {
            return;
        }

        var present = _devices.Items.Where(d => d.IsOk).ToList();
        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            var row = Rows[i];
            var stays = present.Contains(row.Device) && (row.HasStatus || row.Device.Details?.ActivationState == Unactivated);
            if (!stays)
            {
                row.PropertyChanged -= OnRowChanged;
                Rows.RemoveAt(i);
            }
        }

        foreach (var device in present.Where(d => d.Details?.ActivationState == Unactivated))
        {
            if (Rows.All(r => r.Device != device))
            {
                var row = new ActivationRowViewModel(device);
                row.PropertyChanged += OnRowChanged;
                Rows.Add(row);
            }
        }

        Notify();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ActivationRowViewModel.IsSelected))
        {
            Notify();
        }
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(ActivateButtonText));
        ActivateCommand.NotifyCanExecuteChanged();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Activation: {Outcome} ({Detail})")]
    private static partial void LogResult(ILogger logger, ActivationOutcome outcome, string? detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Activation failed")]
    private static partial void LogFailed(ILogger logger, Exception error);
}
