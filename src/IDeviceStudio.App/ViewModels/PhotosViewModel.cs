using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Media;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

/// <summary>One tile in the gallery.</summary>
public sealed partial class PhotoTileViewModel(DevicePhoto photo) : ObservableObject
{
    public DevicePhoto Photo { get; } = photo;

    public bool IsVideo => Photo.Kind == MediaKind.Video;

    public string Extension => Path.GetExtension(Photo.Name).TrimStart('.').ToUpperInvariant();

    public string ToolTip => $"{Photo.Name} · {FirmwareDownloadViewModel.FormatBytes(Photo.Size)}"
        + (Photo.Modified is { } m ? " · " + m.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : string.Empty);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasThumbnail))]
    public partial Bitmap? Thumbnail { get; set; }

    public bool HasThumbnail => Thumbnail is not null;
}

/// <summary>
/// Photos section of the Content page: gallery from DCIM with the device's own thumbnails, export of a selection or
/// everything. Shows pages of <see cref="PageSize"/> tiles so thousands of photos do not load all thumbnails at once.
/// File names are shown, never logged.
/// </summary>
public sealed partial class PhotosViewModel : ViewModelBase, IDisposable
{
    internal const int PageSize = 300;

    private static readonly CompositeFormat s_summaryFormat = CompositeFormat.Parse(Strings.PhotosSummaryFormat);
    private static readonly CompositeFormat s_exportingFormat = CompositeFormat.Parse(Strings.PhotosExportingFormat);
    private static readonly CompositeFormat s_exportedFormat = CompositeFormat.Parse(Strings.PhotosExportedFormat);
    private static readonly CompositeFormat s_moreFormat = CompositeFormat.Parse(Strings.PhotosMoreFormat);

    private readonly IPhotoService _photos;
    private readonly ILogger _logger;
    private IPhotoSession? _session;
    private IReadOnlyList<DevicePhoto> _all = [];
    private CancellationTokenSource? _cts;
    private string? _udid;
    private int _version;

    public PhotosViewModel(IPhotoService photos, ILogger logger)
    {
        _photos = photos;
        _logger = logger;
        SelectedTiles.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ExportText));
            OnPropertyChanged(nameof(HasSelection));
            ExportCommand.NotifyCanExecuteChanged();
        };
    }

    /// <summary>Set by the view: asks for a target folder.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    public ObservableCollection<PhotoTileViewModel> Tiles { get; } = [];

    public ObservableCollection<PhotoTileViewModel> SelectedTiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGallery), nameof(IsEmpty))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    public partial string? SummaryText { get; private set; }

    [ObservableProperty]
    public partial bool CloudPhotosOn { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowGallery), nameof(IsEmpty))]
    public partial bool IsLoaded { get; private set; }

    public bool ShowGallery => IsLoaded && !IsLoading && _all.Count > 0;

    public bool IsEmpty => IsLoaded && !IsLoading && _all.Count == 0;

    [ObservableProperty]
    public partial string? MoreText { get; private set; }

    public bool HasMore => Tiles.Count < _all.Count;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExporting))]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    public partial string? ExportProgress { get; private set; }

    public bool IsExporting => ExportProgress is not null;

    public bool HasSelection => SelectedTiles.Count > 0;

    public string ExportText => SelectedTiles.Count > 0 ? Strings.PhotosExportSelection : Strings.PhotosExportAll;

    /// <summary>Loads the device's photos (again when the device changed).</summary>
    public async Task ShowAsync(string udid, bool force = false)
    {
        if (!force && udid == _udid && (IsLoaded || IsLoading))
        {
            return;
        }

        Reset();
        _udid = udid;
        var version = ++_version;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        IsLoading = true;
        try
        {
            _session = await _photos.OpenAsync(udid, token).ConfigureAwait(true);
            var library = await _session.ListAsync(token).ConfigureAwait(true);
            if (version != _version)
            {
                return;
            }

            _all = library.Items;
            CloudPhotosOn = library.CloudPhotosOn;
            var photos = _all.Count(p => p.Kind == MediaKind.Photo);
            SummaryText = string.Format(CultureInfo.CurrentCulture, s_summaryFormat, photos, _all.Count - photos, FirmwareDownloadViewModel.FormatBytes(_all.Sum(p => p.Size)));
            IsLoaded = true;
            IsLoading = false;
            await AddPageAsync(version, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.AfcException or IDeviceStudio.Native.IDeviceException or IDeviceStudio.Native.ServiceException)
        {
            if (version == _version)
            {
                Error = UserError.From(Strings.PhotosLoadFailed, ex);
                LogLoadFailed(_logger, ex);
            }
        }
        finally
        {
            if (version == _version)
            {
                IsLoading = false;
            }
        }
    }

    /// <summary>Device gone or changed: drop the connection and the pictures.</summary>
    public void Reset()
    {
        _version++;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _session?.Dispose();
        _session = null;
        _udid = null;
        _all = [];
        SelectedTiles.Clear();
        Tiles.Clear();
        SummaryText = null;
        MoreText = null;
        CloudPhotosOn = false;
        IsLoaded = false;
        Error = null;
        Message = null;
        OnPropertyChanged(nameof(HasMore));
    }

    public void Dispose() => Reset();

    [RelayCommand]
    private Task RefreshAsync() => _udid is { } udid ? ShowAsync(udid, force: true) : Task.CompletedTask;

    [RelayCommand]
    private Task MoreAsync() => _cts is { } cts ? AddPageAsync(_version, cts.Token) : Task.CompletedTask;

    private async Task AddPageAsync(int version, CancellationToken token)
    {
        var page = _all.Skip(Tiles.Count).Take(PageSize).Select(p => new PhotoTileViewModel(p)).ToList();
        foreach (var tile in page)
        {
            Tiles.Add(tile);
        }

        MoreText = HasMore ? string.Format(CultureInfo.CurrentCulture, s_moreFormat, _all.Count - Tiles.Count) : null;
        OnPropertyChanged(nameof(HasMore));

        // Thumbnails one after another, in display order.
        foreach (var tile in page)
        {
            if (version != _version || _session is not { } session)
            {
                return;
            }

            try
            {
                if (await session.GetThumbnailAsync(tile.Photo, token).ConfigureAwait(true) is { } jpeg)
                {
                    using var stream = new MemoryStream(jpeg);
                    tile.Thumbnail = Bitmap.DecodeToWidth(stream, 240);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IDeviceStudio.Native.AfcException or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                // The tile keeps its placeholder.
            }
        }
    }

    private bool CanExport => !IsExporting && _all.Count > 0;

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (_session is not { } session || PickFolder is null || _cts is null)
        {
            return;
        }

        var target = await PickFolder().ConfigureAwait(true);
        if (string.IsNullOrEmpty(target))
        {
            return;
        }

        var items = SelectedTiles.Count > 0 ? SelectedTiles.Select(t => t.Photo).ToList() : [.. _all];
        var token = _cts.Token;
        Error = null;
        Message = null;
        var done = 0;
        try
        {
            foreach (var photo in items)
            {
                ExportProgress = string.Format(CultureInfo.CurrentCulture, s_exportingFormat, done + 1, items.Count);
                var path = FreeName(target, photo.Name);
                var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await using (output.ConfigureAwait(true))
                {
                    await session.CopyAsync(photo, output, token).ConfigureAwait(true);
                }

                if (photo.Modified is { } modified)
                {
                    File.SetLastWriteTimeUtc(path, modified.UtcDateTime);
                }

                done++;
            }

            Message = string.Format(CultureInfo.CurrentCulture, s_exportedFormat, done, target);
            LogExported(_logger, done);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = target, UseShellExecute = true })?.Dispose();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or IDeviceStudio.Native.AfcException or System.ComponentModel.Win32Exception)
        {
            Error = UserError.From(Strings.PhotosExportFailed, ex);
            LogExportFailed(_logger, ex, done);
        }
        finally
        {
            ExportProgress = null;
        }
    }

    [RelayCommand]
    private void SelectNone() => SelectedTiles.Clear();

    /// <summary>"IMG_0001.HEIC", or "IMG_0001 (2).HEIC" when the folder already has one (different 1xxAPPLE folders reuse numbers).</summary>
    internal static string FreeName(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var i = 2; File.Exists(path); i++)
        {
            path = Path.Combine(folder, $"{stem} ({i}){extension}");
        }

        return path;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Listing photos failed")]
    private static partial void LogLoadFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Exported {Count} photos and videos")]
    private static partial void LogExported(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Exporting photos failed after {Done} files")]
    private static partial void LogExportFailed(ILogger logger, Exception ex, int done);
}
