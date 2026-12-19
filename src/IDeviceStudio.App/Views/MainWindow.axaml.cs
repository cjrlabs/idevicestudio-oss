using Avalonia.Controls;
using Avalonia.Input;
using IDeviceStudio.App.ViewModels;

namespace IDeviceStudio.App.Views;

public sealed partial class MainWindow : Window
{
    // Previewer only.
    public MainWindow()
    {
        InitializeComponent();
        if (!SystemMotion.AnimationsEnabled)
        {
            PageHost.PageTransition = null;
        }
    }

    public MainWindow(MainWindowViewModel viewModel)
        : this()
    {
        DataContext = viewModel;

        // Check once the window is up, so a slow service query never delays the first frame.
        Opened += async (_, _) =>
        {
            await viewModel.DriverSetup.CheckAsync().ConfigureAwait(true);
            await viewModel.Updates.CheckOnStartAsync().ConfigureAwait(true);
        };
    }

    // Tapping a device (also the already selected one) opens its page.
    private void OnDeviceTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.ShowDeviceCommand.Execute(null);
        }
    }
}
