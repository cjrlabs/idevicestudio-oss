using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using IDeviceStudio.App.Resources;
using IDeviceStudio.App.ViewModels;

namespace IDeviceStudio.App.Views;

public sealed partial class SettingsPageView : UserControl
{
    public SettingsPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is SettingsPageViewModel page)
        {
            page.PickSaveFile = PickZipAsync;
            page.PickFolder = PickFolderAsync;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (DataContext is SettingsPageViewModel page && page.PickSaveFile == PickZipAsync)
        {
            page.PickSaveFile = null;
            page.PickFolder = null;
        }

        base.OnDetachedFromVisualTree(e);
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
            Title = Strings.SettingsPickFolderTitle,
            AllowMultiple = false,
        }).ConfigureAwait(true);

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickZipAsync(string suggestedName)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanSave)
        {
            return null;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.SettingsExportLogs,
            SuggestedFileName = suggestedName,
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType(Strings.SettingsZipFileType) { Patterns = ["*.zip"] }],
        }).ConfigureAwait(true);

        return file?.TryGetLocalPath();
    }
}
