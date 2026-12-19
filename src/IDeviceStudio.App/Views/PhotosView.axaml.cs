using Avalonia.Controls;
using Avalonia.Platform.Storage;
using IDeviceStudio.App.Resources;
using IDeviceStudio.App.ViewModels;

namespace IDeviceStudio.App.Views;

public partial class PhotosView : UserControl
{
    public PhotosView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (DataContext is PhotosViewModel vm)
        {
            vm.PickFolder = PickFolderAsync;
        }

        base.OnDataContextChanged(e);
    }

    private async Task<string?> PickFolderAsync()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanPickFolder)
        {
            return null;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Strings.PhotosPickFolderTitle,
            AllowMultiple = false,
        }).ConfigureAwait(true);

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
