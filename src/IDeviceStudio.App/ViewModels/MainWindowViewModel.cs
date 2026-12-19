using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace IDeviceStudio.App.ViewModels;

/// <summary>Sidebar order. The navigation ListBox in MainWindow.axaml uses the same order.</summary>
public enum AppPage
{
    Start,
    Device,
    Diagnostics,
    Content,
    Backup,
    Firmware,
    Tools,
    Settings,
}

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly Dictionary<AppPage, PageViewModel> _pages;

    public MainWindowViewModel(DevicesViewModel devices, DiagnosticsPageViewModel diagnostics, FirmwarePageViewModel firmware, SettingsPageViewModel settings, DriverSetupViewModel driverSetup, UpdatesViewModel updates, DfuGuideViewModel dfu, BackupPageViewModel backup, ContentPageViewModel content, ToolsPageViewModel tools, Settings.AppSettings appSettings, IDeviceStudio.Core.Devices.IDeviceInfoService info, Microsoft.Extensions.Logging.ILogger<DevicePageViewModel> deviceLogger)
    {
        Updates = updates;
        Devices = devices;
        DriverSetup = driverSetup;
        _pages = new()
        {
            [AppPage.Start] = new StartPageViewModel(Navigate),
            [AppPage.Device] = new DevicePageViewModel(devices, dfu, appSettings, new RawDetailsViewModel(info, deviceLogger)),
            [AppPage.Diagnostics] = diagnostics,
            [AppPage.Content] = content,
            [AppPage.Backup] = backup,
            [AppPage.Firmware] = firmware,
            [AppPage.Tools] = tools,
            [AppPage.Settings] = settings,
        };
        CurrentPage = _pages[AppPage.Start];
    }

    public DevicesViewModel Devices { get; }

    /// <summary>Covers the pages while Apple's driver is missing.</summary>
    public DriverSetupViewModel DriverSetup { get; }

    public UpdatesViewModel Updates { get; }

    /// <summary>Sidebar "Update available" opens the settings page.</summary>
    [RelayCommand]
    private void ShowUpdates() => Navigate(AppPage.Settings);

    [ObservableProperty]
    public partial int SelectedPageIndex { get; set; }

    [ObservableProperty]
    public partial PageViewModel CurrentPage { get; private set; }

    /// <summary>Selecting a device in the sidebar opens its page.</summary>
    [RelayCommand]
    private void ShowDevice() => Navigate(AppPage.Device);

    private void Navigate(AppPage page) => SelectedPageIndex = (int)page;

    partial void OnSelectedPageIndexChanged(int value)
    {
        if (Enum.IsDefined((AppPage)value))
        {
            var next = _pages[(AppPage)value];
            if (next != CurrentPage)
            {
                CurrentPage.OnNavigatedFrom();
                CurrentPage = next;
                next.OnNavigatedTo();
            }
        }
    }
}

public abstract class PageViewModel : ViewModelBase
{
    public virtual void OnNavigatedTo()
    {
    }

    public virtual void OnNavigatedFrom()
    {
    }
}

public sealed partial class StartPageViewModel(Action<AppPage> navigate) : PageViewModel
{
    [RelayCommand]
    private void Open(AppPage page) => navigate(page);
}

public sealed partial class DevicePageViewModel : PageViewModel
{
    public DevicePageViewModel(DevicesViewModel devices, DfuGuideViewModel dfu, Settings.AppSettings settings, RawDetailsViewModel rawDetails)
    {
        Devices = devices;
        Dfu = dfu;
        Settings = settings;
        RawDetails = rawDetails;
        rawDetails.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RawDetailsViewModel.IsOpen))
            {
                Refresh();
            }
        };
        devices.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DevicesViewModel.HasSelection))
            {
                Refresh();
            }
        };
        dfu.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(DfuGuideViewModel.IsOpen))
            {
                Refresh();
            }
        };
    }

    public DevicesViewModel Devices { get; }

    /// <summary>Covers the device page while open: the device disappears and reappears during the guide.</summary>
    public DfuGuideViewModel Dfu { get; }

    /// <summary>Expert mode shows "All values …".</summary>
    public Settings.AppSettings Settings { get; }

    /// <summary>Covers the device page while open.</summary>
    public RawDetailsViewModel RawDetails { get; }

    public bool ShowEmpty => !Devices.HasSelection && !Dfu.IsOpen;

    public bool ShowDevice => Devices.HasSelection && !Dfu.IsOpen && !RawDetails.IsOpen;

    public bool ShowRawDetails => RawDetails.IsOpen && !Dfu.IsOpen;

    [RelayCommand]
    private async Task OpenRawDetailsAsync(DeviceItemViewModel? device)
    {
        if (device is { IsOk: true })
        {
            await RawDetails.OpenAsync(device).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void OpenDfuGuide(DeviceItemViewModel? device)
    {
        if (device is { CanOpenDfuGuide: true })
        {
            Dfu.Open(device);
        }
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(ShowDevice));
        OnPropertyChanged(nameof(ShowRawDetails));
    }
}

public sealed class PlaceholderPageViewModel(string title) : PageViewModel
{
    public string Title { get; } = title;
}
