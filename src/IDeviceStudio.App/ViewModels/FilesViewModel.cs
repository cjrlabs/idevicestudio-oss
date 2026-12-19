using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Apps;
using IDeviceStudio.Core.Media;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

/// <summary>Where files come from: the media area or one app's Documents.</summary>
public sealed class FileSourceViewModel(string title, string? bundleId)
{
    public string Title { get; } = title;

    /// <summary>null: media area.</summary>
    public string? BundleId { get; } = bundleId;
}

public sealed class FileEntryViewModel(DeviceFileEntry entry)
{
    public DeviceFileEntry Entry { get; } = entry;

    public string Name => Entry.Name;

    public bool IsDirectory => Entry.IsDirectory;

    public string SizeText => Entry.IsDirectory ? string.Empty : FirmwareDownloadViewModel.FormatBytes(Entry.Size);

    public string ModifiedText => Entry.Modified?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? string.Empty;
}

/// <summary>
/// Files section of the Content page: browse the media area and app documents (file sharing), upload, download,
/// delete. File names are shown, never logged.
/// </summary>
public sealed partial class FilesViewModel : ViewModelBase, IDisposable
{
    /// <summary>Folders in the media area whose content belongs to the system (Photos library, music sync …).</summary>
    private static readonly string[] s_protectedMediaFolders = ["DCIM", "PhotoData", "iTunes_Control", "Photos", "MediaAnalysis", "Purchases", "Recordings"];

    private static readonly CompositeFormat s_progressFormat = CompositeFormat.Parse(Strings.FilesProgressFormat);
    private static readonly CompositeFormat s_downloadedFormat = CompositeFormat.Parse(Strings.FilesDownloadedFormat);
    private static readonly CompositeFormat s_uploadedFormat = CompositeFormat.Parse(Strings.FilesUploadedFormat);
    private static readonly CompositeFormat s_deleteFormat = CompositeFormat.Parse(Strings.FilesDeleteConfirmFormat);

    private readonly IFileService _files;
    private readonly IAppService _apps;
    private readonly ILogger _logger;
    private IFileSession? _session;
    private string? _udid;
    private int _version;
    private CancellationTokenSource? _cts;

    public FilesViewModel(IFileService files, IAppService apps, ILogger logger)
    {
        _files = files;
        _apps = apps;
        _logger = logger;
        SelectedEntries.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DownloadText));
            OnPropertyChanged(nameof(HasSelection));
            DownloadCommand.NotifyCanExecuteChanged();
            AskDeleteCommand.NotifyCanExecuteChanged();
            IsConfirmingDelete = false;
        };
    }

    /// <summary>Set by the view.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    /// <summary>Set by the view: local files to upload.</summary>
    public Func<Task<IReadOnlyList<string>>>? PickFiles { get; set; }

    public ObservableCollection<FileSourceViewModel> Sources { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LocationText))]
    [NotifyCanExecuteChangedFor(nameof(AskDeleteCommand))]
    public partial FileSourceViewModel? Source { get; set; }

    public ObservableCollection<FileEntryViewModel> Entries { get; } = [];

    public ObservableCollection<FileEntryViewModel> SelectedEntries { get; } = [];

    public bool HasSelection => SelectedEntries.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoUp), nameof(LocationText))]
    public partial string CurrentPath { get; private set; } = string.Empty;

    private string Root => _session?.Root ?? string.Empty;

    public bool CanGoUp => CurrentPath.Length > Root.Length;

    public string LocationText
    {
        get
        {
            var inner = CurrentPath.Length > Root.Length ? CurrentPath[Root.Length..].TrimStart('/') : string.Empty;
            return (Source?.Title ?? string.Empty) + (inner.Length > 0 ? " / " + inner.Replace("/", " / ", StringComparison.Ordinal) : string.Empty);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    public partial bool IsLoading { get; private set; }

    public bool ShowList => !IsLoading && _session is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(DownloadCommand), nameof(UploadCommand), nameof(AskDeleteCommand))]
    public partial string? Progress { get; private set; }

    public bool IsBusy => Progress is not null;

    [ObservableProperty]
    public partial bool IsConfirmingDelete { get; private set; }

    [ObservableProperty]
    public partial string? DeleteText { get; private set; }

    public string DownloadText => HasSelection ? Strings.FilesDownloadSelection : Strings.FilesDownloadFolder;

    /// <summary>Loads the sources and opens the media area.</summary>
    public async Task ShowAsync(string udid, bool force = false)
    {
        if (!force && udid == _udid)
        {
            return;
        }

        Reset();
        _udid = udid;
        var version = _version;
        Sources.Add(new FileSourceViewModel(Strings.FilesMediaArea, null));
        Source = Sources[0];
        try
        {
            var apps = await _apps.ListAsync(udid).ConfigureAwait(true);
            if (version != _version)
            {
                return;
            }

            foreach (var app in apps.Where(a => a.SharesFiles))
            {
                Sources.Add(new FileSourceViewModel(app.Name, app.BundleId));
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.InstProxyException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
        {
            // Without the app list, the media area still works.
            LogAppsFailed(_logger, ex);
        }
    }

    public void Reset()
    {
        _version++;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _session?.Dispose();
        _session = null;
        _udid = null;
        Sources.Clear();
        Source = null;
        Entries.Clear();
        SelectedEntries.Clear();
        CurrentPath = string.Empty;
        Error = null;
        Message = null;
        IsConfirmingDelete = false;
        OnPropertyChanged(nameof(ShowList));
        NotifyCommands();
    }

    public void Dispose() => Reset();

    private void NotifyCommands()
    {
        DownloadCommand.NotifyCanExecuteChanged();
        UploadCommand.NotifyCanExecuteChanged();
        AskDeleteCommand.NotifyCanExecuteChanged();
    }

    partial void OnSourceChanged(FileSourceViewModel? value)
    {
        if (value is not null && _udid is { } udid)
        {
            _ = OpenSourceAsync(udid, value);
        }
    }

    private async Task OpenSourceAsync(string udid, FileSourceViewModel source)
    {
        var version = ++_version;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _session?.Dispose();
        _session = null;
        NotifyCommands();
        Entries.Clear();
        Error = null;
        Message = null;
        IsLoading = true;
        try
        {
            var session = await _files.OpenAsync(udid, source.BundleId, _cts.Token).ConfigureAwait(true);
            if (version != _version)
            {
                session.Dispose();
                return;
            }

            _session = session;
            NotifyCommands();
            await NavigateAsync(session.Root).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            if (version == _version)
            {
                Error = UserError.From(Strings.FilesLoadFailed, ex);
                LogLoadFailed(_logger, ex);
            }
        }
        finally
        {
            if (version == _version)
            {
                IsLoading = false;
                OnPropertyChanged(nameof(ShowList));
            }
        }
    }

    private async Task NavigateAsync(string path)
    {
        if (_session is not { } session)
        {
            return;
        }

        IsConfirmingDelete = false;
        try
        {
            var list = await session.ListAsync(path).ConfigureAwait(true);
            Entries.Clear();
            SelectedEntries.Clear();
            foreach (var entry in list)
            {
                Entries.Add(new FileEntryViewModel(entry));
            }

            CurrentPath = path;
            OnPropertyChanged(nameof(LocationText));
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            Error = UserError.From(Strings.FilesLoadFailed, ex);
            LogLoadFailed(_logger, ex);
        }
    }

    [RelayCommand]
    private Task OpenAsync(FileEntryViewModel? entry)
        => entry is { IsDirectory: true } ? NavigateAsync(entry.Entry.Path) : Task.CompletedTask;

    [RelayCommand]
    private Task GoUpAsync()
    {
        if (!CanGoUp)
        {
            return Task.CompletedTask;
        }

        var slash = CurrentPath.LastIndexOf('/');
        var parent = slash <= 0 ? string.Empty : CurrentPath[..slash];
        return NavigateAsync(parent.Length < Root.Length ? Root : parent);
    }

    [RelayCommand]
    private Task RefreshAsync() => NavigateAsync(CurrentPath);

    // ---- Download ----

    private bool CanTransfer => !IsBusy && _session is not null;

    [RelayCommand(CanExecute = nameof(CanTransfer))]
    private async Task DownloadAsync()
    {
        if (_session is not { } session || PickFolder is null || await PickFolder().ConfigureAwait(true) is not { Length: > 0 } target)
        {
            return;
        }

        var roots = HasSelection ? SelectedEntries.Select(e => e.Entry).ToList() : [.. Entries.Select(e => e.Entry)];
        var token = BeginTransfer();
        var done = 0;
        try
        {
            // Expand folders first so the progress has a total.
            var files = new List<(DeviceFileEntry Entry, string Local)>();
            foreach (var root in roots)
            {
                await CollectAsync(session, root, target, files, token).ConfigureAwait(true);
            }

            foreach (var (entry, local) in files)
            {
                Progress = string.Format(CultureInfo.CurrentCulture, s_progressFormat, done + 1, files.Count);
                Directory.CreateDirectory(Path.GetDirectoryName(local)!);
                var output = new FileStream(local, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await using (output.ConfigureAwait(true))
                {
                    await session.DownloadAsync(entry.Path, output, token).ConfigureAwait(true);
                }

                if (entry.Modified is { } modified)
                {
                    File.SetLastWriteTimeUtc(local, modified.UtcDateTime);
                }

                done++;
            }

            Message = string.Format(CultureInfo.CurrentCulture, s_downloadedFormat, done, target);
            LogDownloaded(_logger, done);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = target, UseShellExecute = true })?.Dispose();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsDeviceError(ex) || ex is UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Error = UserError.From(Strings.FilesTransferFailed, ex);
            LogTransferFailed(_logger, ex, done);
        }
        finally
        {
            Progress = null;
        }
    }

    private static async Task CollectAsync(IFileSession session, DeviceFileEntry entry, string local, List<(DeviceFileEntry, string)> files, CancellationToken token)
    {
        var path = Path.Combine(local, Safe(entry.Name));
        if (!entry.IsDirectory)
        {
            files.Add((entry, path));
            return;
        }

        Directory.CreateDirectory(path);
        foreach (var child in await session.ListAsync(entry.Path, token).ConfigureAwait(true))
        {
            await CollectAsync(session, child, path, files, token).ConfigureAwait(true);
        }
    }

    // ---- Upload ----

    [RelayCommand(CanExecute = nameof(CanTransfer))]
    private async Task UploadAsync()
    {
        if (_session is not { } session || PickFiles is null)
        {
            return;
        }

        var paths = await PickFiles().ConfigureAwait(true);
        if (paths.Count == 0)
        {
            return;
        }

        var token = BeginTransfer();
        var done = 0;
        try
        {
            foreach (var local in paths)
            {
                Progress = string.Format(CultureInfo.CurrentCulture, s_progressFormat, done + 1, paths.Count);
                var input = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: false);
                await using (input.ConfigureAwait(true))
                {
                    await session.UploadAsync(input, CombinePath(CurrentPath, Path.GetFileName(local)), null, token).ConfigureAwait(true);
                }

                done++;
            }

            Message = string.Format(CultureInfo.CurrentCulture, s_uploadedFormat, done);
            LogUploaded(_logger, done);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsDeviceError(ex) || ex is UnauthorizedAccessException)
        {
            Error = UserError.From(Strings.FilesTransferFailed, ex);
            LogTransferFailed(_logger, ex, done);
        }
        finally
        {
            Progress = null;
        }

        await NavigateAsync(CurrentPath).ConfigureAwait(true);
    }

    [RelayCommand]
    private void CancelTransfer() => _cts?.Cancel();

    // ---- Delete ----

    private bool CanDelete => !IsBusy && HasSelection && SelectedEntries.All(e => !IsProtected(Source?.BundleId is null, e.Entry.Path));

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void AskDelete()
    {
        DeleteText = string.Format(CultureInfo.CurrentCulture, s_deleteFormat, SelectedEntries.Count);
        IsConfirmingDelete = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsConfirmingDelete = false;

    [RelayCommand]
    private async Task DeleteAsync()
    {
        IsConfirmingDelete = false;
        if (_session is not { } session || !CanDelete)
        {
            return;
        }

        var items = SelectedEntries.Select(e => e.Entry.Path).ToList();
        Error = null;
        Message = null;
        try
        {
            foreach (var path in items)
            {
                await session.DeleteAsync(path).ConfigureAwait(true);
            }

            LogDeleted(_logger, items.Count);
        }
        catch (Exception ex) when (IsDeviceError(ex))
        {
            Error = UserError.From(Strings.FilesDeleteFailed, ex);
            LogTransferFailed(_logger, ex, 0);
        }

        await NavigateAsync(CurrentPath).ConfigureAwait(true);
    }

    /// <summary>
    /// In the media area, top-level folders and everything in system folders (Photos library, music sync …) stay:
    /// deleting there breaks the Photos or Music app. App documents are the user's own.
    /// </summary>
    internal static bool IsProtected(bool mediaArea, string path)
    {
        if (!mediaArea)
        {
            return false;
        }

        var first = path.Split('/', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } parts ? parts : [];
        return first.Length <= 1 || s_protectedMediaFolders.Contains(first[0], StringComparer.OrdinalIgnoreCase) || first[0].StartsWith("com.apple.", StringComparison.Ordinal);
    }

    private CancellationToken BeginTransfer()
    {
        Error = null;
        Message = null;
        IsConfirmingDelete = false;
        _cts ??= new CancellationTokenSource();
        if (_cts.IsCancellationRequested)
        {
            _cts.Dispose();
            _cts = new CancellationTokenSource();
        }

        return _cts.Token;
    }

    private static string CombinePath(string folder, string name) => folder.Length == 0 ? name : folder.TrimEnd('/') + "/" + name;

    private static bool IsDeviceError(Exception ex) => ex is InvalidOperationException or IOException
        or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.AfcException or IDeviceStudio.Native.HouseArrestException
        or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException;

    private static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = string.Concat(name.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c)).TrimEnd('.', ' ');
        return safe.Length == 0 ? "_" : safe;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Apps with file sharing not listed")]
    private static partial void LogAppsFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading device files failed")]
    private static partial void LogLoadFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloaded {Count} files from the device")]
    private static partial void LogDownloaded(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Uploaded {Count} files to the device")]
    private static partial void LogUploaded(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Count} entries on the device")]
    private static partial void LogDeleted(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "File transfer failed after {Done} files")]
    private static partial void LogTransferFailed(ILogger logger, Exception ex, int done);
}
