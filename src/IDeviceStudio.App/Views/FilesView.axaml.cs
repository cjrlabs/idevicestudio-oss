using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using IDeviceStudio.App.Resources;
using IDeviceStudio.App.ViewModels;

namespace IDeviceStudio.App.Views;

public partial class FilesView : UserControl
{
    public FilesView()
    {
        InitializeComponent();
        List.DoubleTapped += (_, _) => Open();
        List.KeyDown += (_, e) =>
        {
            if (DataContext is not FilesViewModel vm)
            {
                return;
            }

            if (e.Key == Key.Enter)
            {
                Open();
                e.Handled = true;
            }
            else if (e.Key == Key.Back)
            {
                vm.GoUpCommand.Execute(null);
                e.Handled = true;
            }
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (DataContext is FilesViewModel vm)
        {
            vm.PickFolder = PickFolderAsync;
            vm.PickFiles = PickFilesAsync;
        }

        base.OnDataContextChanged(e);
    }

    private void Open()
    {
        if (DataContext is FilesViewModel vm && List.SelectedItem is FileEntryViewModel entry)
        {
            vm.OpenCommand.Execute(entry);
        }
    }

    private async Task<string?> PickFolderAsync()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanPickFolder)
        {
            return null;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Strings.FilesPickFolderTitle, AllowMultiple = false }).ConfigureAwait(true);
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanOpen)
        {
            return [];
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Strings.FilesPickFilesTitle, AllowMultiple = true }).ConfigureAwait(true);
        return [.. files.Select(f => f.TryGetLocalPath()).OfType<string>()];
    }
}
