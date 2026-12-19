using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Core.Maintenance;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

/// <summary>One trusted device in the erase list.</summary>
public sealed partial class EraseRowViewModel : ObservableObject
{
    public EraseRowViewModel(DeviceItemViewModel device)
    {
        Device = device;
        device.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(DeviceItemViewModel.Details) or "")
            {
                OnPropertyChanged(nameof(FindMy));
                OnPropertyChanged(nameof(FindMyText));
                OnPropertyChanged(nameof(FindMyIsOff));
            }
        };
    }

    public DeviceItemViewModel Device { get; }

    public string Title => Device.Title;

    public string Subtitle => Device.Subtitle;

    public FindMyStatus FindMy => Device.Details?.FindMy ?? FindMyStatus.Unknown;

    public string FindMyText => FindMy switch
    {
        FindMyStatus.On => Strings.EraseFindMyOn,
        FindMyStatus.Off => Strings.EraseFindMyOff,
        _ => Strings.EraseFindMyUnknown,
    };

    public bool FindMyIsOff => FindMy == FindMyStatus.Off;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>Set after the request: "erasing" or the error.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    public partial string? Status { get; set; }

    public bool HasStatus => Status is not null;

    [ObservableProperty]
    public partial bool Failed { get; set; }
}

/// <summary>
/// "Erase device" on the Tools page: erase all content and settings on one or more trusted devices (no flash).
/// Explicit confirmation and the Find My state of every device come first; Activation Lock is never touched.
/// </summary>
public sealed partial class EraseViewModel : ObservableObject
{
    private static readonly CompositeFormat s_buttonFormat = CompositeFormat.Parse(Strings.EraseButtonFormat);

    private readonly DevicesViewModel _devices;
    private readonly IEraseService _service;
    private readonly ILogger _logger;

    public EraseViewModel(DevicesViewModel devices, IEraseService service, ILogger logger)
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

    public ObservableCollection<EraseRowViewModel> Rows { get; } = [];

    public bool HasRows => Rows.Count > 0;

    public int SelectedCount => Rows.Count(r => r.IsSelected);

    public string EraseButtonText => string.Format(CultureInfo.CurrentCulture, s_buttonFormat, SelectedCount);

    /// <summary>Some selected device has Find My on or doesn't report it.</summary>
    public bool ShowFindMyWarning => Rows.Any(r => r.IsSelected && !r.FindMyIsOff);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EraseCommand))]
    public partial bool Confirmed { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EraseCommand))]
    public partial bool IsErasing { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    private bool CanErase => Confirmed && !IsErasing && SelectedCount > 0;

    [RelayCommand(CanExecute = nameof(CanErase))]
    private async Task EraseAsync()
    {
        var selected = Rows.Where(r => r.IsSelected).ToList();
        IsErasing = true;
        Message = null;
        var accepted = 0;
        try
        {
            // One after another: each request returns as soon as the device accepted it.
            foreach (var row in selected)
            {
                row.Failed = false;
                row.Status = Strings.EraseRowSending;
                try
                {
                    var restarted = await _service.EraseAsync(row.Device.Udid).ConfigureAwait(true);
                    row.Status = restarted ? Strings.EraseRowAccepted : Strings.EraseRowRestartManually;
                    accepted++;
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.McInstallException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
                {
                    LogEraseFailed(_logger, ex);
                    row.Failed = true;
                    row.Status = ex is IDeviceStudio.Native.LockdownException { Error: IDeviceStudio.Native.LockdownError.InvalidService }
                        ? Strings.EraseRowNotReady
                        : UserError.From(Strings.EraseRowFailed, ex).Message;
                }

                row.IsSelected = false;
            }
        }
        finally
        {
            IsErasing = false;
            Confirmed = false;
        }

        LogErased(_logger, accepted, selected.Count);
        Message = accepted > 0 ? Strings.EraseStarted : null;
        Notify();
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
        if (e.PropertyName is nameof(DeviceItemViewModel.Snapshot) or nameof(DeviceItemViewModel.IsRestarting) or "")
        {
            Sync();
        }
    }

    /// <summary>Rows = trusted devices in normal mode; keeps selection of devices that stay.</summary>
    private void Sync()
    {
        var ready = _devices.Items.Where(d => d.IsOk).ToList();
        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            if (!ready.Contains(Rows[i].Device))
            {
                Rows[i].PropertyChanged -= OnRowChanged;
                Rows.RemoveAt(i);
            }
        }

        foreach (var device in ready)
        {
            if (Rows.All(r => r.Device != device))
            {
                var row = new EraseRowViewModel(device);
                row.PropertyChanged += OnRowChanged;
                Rows.Add(row);
            }
        }

        Notify();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EraseRowViewModel.IsSelected) or nameof(EraseRowViewModel.FindMy))
        {
            Notify();
        }
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(EraseButtonText));
        OnPropertyChanged(nameof(ShowFindMyWarning));
        EraseCommand.NotifyCanExecuteChanged();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Erase request failed")]
    private static partial void LogEraseFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Erase accepted by {Accepted} of {Requested} devices")]
    private static partial void LogErased(ILogger logger, int accepted, int requested);
}
