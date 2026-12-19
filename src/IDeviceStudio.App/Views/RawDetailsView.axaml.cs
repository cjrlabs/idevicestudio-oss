using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using IDeviceStudio.App.Resources;
using IDeviceStudio.App.ViewModels;

namespace IDeviceStudio.App.Views;

public partial class RawDetailsView : UserControl
{
    public RawDetailsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is RawDetailsViewModel vm)
            {
                vm.PickSaveFile = PickSaveFileAsync;
                vm.CopyToClipboard = CopyAsync;
            }
        };
    }

    private async Task CopyAsync(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
        }
    }

    private async Task<string?> PickSaveFileAsync(string suggestedName, string extension)
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanSave)
        {
            return null;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.RawDetailsSaveTitle,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = ["*." + extension] }],
        }).ConfigureAwait(true);

        return file?.TryGetLocalPath();
    }
}
