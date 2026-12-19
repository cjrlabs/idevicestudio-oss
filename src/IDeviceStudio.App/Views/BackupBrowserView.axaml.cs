using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using IDeviceStudio.App.Resources;
using IDeviceStudio.App.ViewModels;

namespace IDeviceStudio.App.Views;

public partial class BackupBrowserView : UserControl
{
    public BackupBrowserView()
    {
        InitializeComponent();
        Items.DoubleTapped += (_, _) => Activate();
        Items.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Activate();
                e.Handled = true;
            }
            else if (e.Key == Key.Back && DataContext is BackupBrowserViewModel { CanGoUp: true } vm)
            {
                vm.GoUpCommand.Execute(null);
                e.Handled = true;
            }
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (DataContext is BackupBrowserViewModel vm)
        {
            vm.PickFolder = PickFolderAsync;
            vm.PickSaveFile = PickSaveFileAsync;
        }

        base.OnDataContextChanged(e);
    }

    private void Activate()
    {
        if (DataContext is BackupBrowserViewModel vm)
        {
            vm.ActivateCommand.Execute(vm.SelectedItem);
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
            Title = Strings.ContactsSaveTitle,
            SuggestedFileName = suggestedName,
            DefaultExtension = extension,
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = ["*." + extension] }],
        }).ConfigureAwait(true);

        return file?.TryGetLocalPath();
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
            Title = Strings.BackupExportPickTitle,
            AllowMultiple = false,
        }).ConfigureAwait(true);

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
