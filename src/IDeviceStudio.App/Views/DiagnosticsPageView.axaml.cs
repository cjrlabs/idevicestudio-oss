using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using IDeviceStudio.App.Resources;
using IDeviceStudio.App.ViewModels;
using IDeviceStudio.Core.Diagnostics;

namespace IDeviceStudio.App.Views;

public partial class DiagnosticsPageView : UserControl
{
    private LiveLogViewModel? _log;
    private bool _scrollPending;

    public DiagnosticsPageView()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_log is not null)
        {
            _log.EntriesAppended -= OnEntriesAppended;
            _log = null;
        }

        if (DataContext is DiagnosticsPageViewModel page)
        {
            page.PickFolder = PickFolderAsync;
            page.Log.PickSaveFile = PickLogFileAsync;
            _log = page.Log;
            _log.EntriesAppended += OnEntriesAppended;
        }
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
            Title = Strings.CrashPickFolderTitle,
            AllowMultiple = false,
        }).ConfigureAwait(true);

        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }

    private async Task<string?> PickLogFileAsync()
    {
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null || !storage.CanSave)
        {
            return null;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.LogSaveTitle,
            SuggestedFileName = string.Create(CultureInfo.InvariantCulture, $"device-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt"),
            DefaultExtension = "txt",
            FileTypeChoices = [new FilePickerFileType(Strings.LogFileType) { Patterns = ["*.txt"] }],
        }).ConfigureAwait(true);

        return file?.TryGetLocalPath();
    }

    // Flyout content lives in a popup; plain handlers avoid fragile cross-tree bindings.
    private void OnConfirmDelete(object? sender, RoutedEventArgs e)
    {
        DeleteButton.Flyout?.Hide();
        if (DataContext is DiagnosticsPageViewModel page)
        {
            page.DeleteSelectedCommand.Execute(null);
        }
    }

    private void OnReportDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is DiagnosticsPageViewModel page
            && (e.Source as Control)?.DataContext is CrashReportItemViewModel item)
        {
            page.ViewCommand.Execute(item);
        }
    }

    /// <summary>Follow the end of the log (once per layout pass, however many batches arrive).</summary>
    private void OnEntriesAppended(object? sender, EventArgs e)
    {
        if (_scrollPending || _log is null || _log.IsPaused || !LogList.IsEffectivelyVisible)
        {
            return;
        }

        _scrollPending = true;
        Dispatcher.UIThread.Post(
            () =>
            {
                _scrollPending = false;
                if (_log is { Visible.Count: > 0 } log && !log.IsPaused)
                {
                    LogList.ScrollIntoView(log.Visible.Count - 1);
                }
            },
            DispatcherPriority.Background);
    }

    /// <summary>Ctrl+C copies the selected rows as raw log lines, in list order.</summary>
    private async void OnLogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.C || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || _log is null)
        {
            return;
        }

        var selected = LogList.Selection.SelectedItems.OfType<SyslogEntry>().ToHashSet();
        if (selected.Count == 0)
        {
            return;
        }

        e.Handled = true;
        var text = LiveLogViewModel.ToText(_log.Visible.Where(selected.Contains));
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
        }
    }
}
