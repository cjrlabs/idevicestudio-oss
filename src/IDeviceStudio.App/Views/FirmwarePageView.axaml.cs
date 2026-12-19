using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using IDeviceStudio.App.ViewModels;

namespace IDeviceStudio.App.Views;

public sealed partial class FirmwarePageView : UserControl
{
    public FirmwarePageView()
    {
        InitializeComponent();
    }

    private void OnConfirmDelete(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control button)
        {
            return;
        }

        // Read the row first: closing the flyout detaches its content, which clears the inherited DataContext.
        var item = button.DataContext as FirmwareItemViewModel;
        button.FindLogicalAncestorOfType<Popup>()?.Close();
        item?.Download.DeleteCommand.Execute(null);
    }
}
