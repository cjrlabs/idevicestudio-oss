using Avalonia.Controls;
using Avalonia.Platform.Storage;
using IDeviceStudio.App.Resources;
using IDeviceStudio.App.ViewModels;

namespace IDeviceStudio.App.Views;

public partial class ContentPageView : UserControl
{
    public ContentPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (DataContext is ContentPageViewModel vm)
        {
            vm.PickIpa = PickIpaAsync;
        }

        base.OnDataContextChanged(e);
    }

    private async Task<string?> PickIpaAsync()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanOpen)
        {
            return null;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.AppsPickIpaTitle,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType(Strings.AppsIpaFileType) { Patterns = ["*.ipa"] }],
        }).ConfigureAwait(true);

        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }
}
