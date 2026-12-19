using Avalonia.Controls;
using Avalonia.Interactivity;
using IDeviceStudio.App.ViewModels;

namespace IDeviceStudio.App.Views;

public sealed partial class DevicePageView : UserControl
{
    public DevicePageView()
    {
        InitializeComponent();
    }

    // Flyout content lives in its own popup: call the view model directly instead of binding
    // across the popup boundary, then close the flyout.
    private void OnConfirmRestart(object? sender, RoutedEventArgs e)
    {
        RestartButton.Flyout?.Hide();
        if (DataContext is DevicePageViewModel page)
        {
            page.Devices.RestartCommand.Execute(page.Devices.Selected);
        }
    }

    private void OnConfirmEnterRecovery(object? sender, RoutedEventArgs e)
    {
        EnterRecoveryButton.Flyout?.Hide();
        if (DataContext is DevicePageViewModel page)
        {
            page.Devices.EnterRecoveryCommand.Execute(page.Devices.Selected);
        }
    }

    private void OnConfirmShutdown(object? sender, RoutedEventArgs e)
    {
        ShutdownButton.Flyout?.Hide();
        if (DataContext is DevicePageViewModel page)
        {
            page.Devices.ShutdownCommand.Execute(page.Devices.Selected);
        }
    }
}
