using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Devices;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

/// <summary>
/// Expert mode: every raw value of a device (lockdown domains + battery IORegistry) with search, copy and export.
/// Contains serial, IMEI, UDID …: shown and exported on request, never logged.
/// </summary>
public sealed partial class RawDetailsViewModel : ObservableObject
{
    private static readonly CompositeFormat s_countFormat = CompositeFormat.Parse(Strings.RawDetailsCountFormat);
    private static readonly CompositeFormat s_exportedFormat = CompositeFormat.Parse(Strings.RawDetailsExportedFormat);

    private readonly IDeviceInfoService _info;
    private readonly ILogger _logger;
    private IReadOnlyList<RawDeviceValue> _all = [];
    private int _version;

    public RawDetailsViewModel(IDeviceInfoService info, ILogger logger)
    {
        _info = info;
        _logger = logger;
    }

    /// <summary>Set by the view: save dialog (suggested name, extension) → path or null.</summary>
    public Func<string, string, Task<string?>>? PickSaveFile { get; set; }

    /// <summary>Set by the view: puts text on the clipboard.</summary>
    public Func<string, Task>? CopyToClipboard { get; set; }

    public ObservableCollection<RawDeviceValue> Rows { get; } = [];

    [ObservableProperty]
    public partial bool IsOpen { get; private set; }

    [ObservableProperty]
    public partial string DeviceTitle { get; private set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError), nameof(ShowList))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool ShowList => !IsLoading && Error is null;

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? CountText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    private string? _udid;

    public async Task OpenAsync(DeviceItemViewModel device)
    {
        ArgumentNullException.ThrowIfNull(device);
        _udid = device.Udid;
        DeviceTitle = device.Title;
        SearchText = string.Empty;
        Message = null;
        IsOpen = true;
        await LoadAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private void Close()
    {
        IsOpen = false;
        _version++;
        _all = [];
        Rows.Clear();
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync();

    private async Task LoadAsync()
    {
        if (_udid is null)
        {
            return;
        }

        var version = ++_version;
        IsLoading = true;
        Error = null;
        try
        {
            var values = await _info.ReadAllValuesAsync(_udid).ConfigureAwait(true);
            if (version != _version)
            {
                return;
            }

            _all = values;
            ApplyFilter();
            LogRead(_logger, values.Count);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or IDeviceStudio.Native.LockdownException or IDeviceStudio.Native.IDeviceException)
        {
            if (version == _version)
            {
                LogFailed(_logger, ex);
                Error = UserError.From(Strings.RawDetailsFailed, ex);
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

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var term = SearchText.Trim();
        Rows.Clear();
        foreach (var row in _all)
        {
            if (term.Length == 0
                || row.Key.Contains(term, StringComparison.OrdinalIgnoreCase)
                || row.Value.Contains(term, StringComparison.OrdinalIgnoreCase)
                || row.Source.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                Rows.Add(row);
            }
        }

        CountText = string.Format(CultureInfo.CurrentCulture, s_countFormat, Rows.Count, _all.Count);
    }

    [RelayCommand]
    private async Task CopyAsync()
    {
        if (CopyToClipboard is not null && Rows.Count > 0)
        {
            await CopyToClipboard(ToText(Rows)).ConfigureAwait(true);
            Message = Strings.RawDetailsCopied;
        }
    }

    [RelayCommand]
    private Task ExportTextAsync() => ExportAsync("txt", ToText(_all));

    [RelayCommand]
    private Task ExportJsonAsync() => ExportAsync("json", ToJson(_all));

    private async Task ExportAsync(string extension, string content)
    {
        if (PickSaveFile is null || _all.Count == 0)
        {
            return;
        }

        var name = string.Create(CultureInfo.InvariantCulture, $"{DeviceTitle} {DateTime.Now:yyyy-MM-dd}");
        var path = await PickSaveFile(name, extension).ConfigureAwait(true);
        if (path is null)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).ConfigureAwait(true);
            Message = string.Format(CultureInfo.CurrentCulture, s_exportedFormat, Path.GetFileName(path));
            LogExported(_logger, extension);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = UserError.From(Strings.RawDetailsExportFailed, ex);
        }
    }

    internal static string ToText(IEnumerable<RawDeviceValue> rows)
    {
        var text = new StringBuilder();
        string? source = null;
        foreach (var row in rows)
        {
            if (row.Source != source)
            {
                source = row.Source;
                text.Append(text.Length > 0 ? "\n" : string.Empty).Append('[').Append(source).Append("]\n");
            }

            text.Append(row.Key).Append(" = ").Append(row.Value).Append('\n');
        }

        return text.ToString();
    }

    internal static string ToJson(IEnumerable<RawDeviceValue> rows)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            foreach (var group in rows.GroupBy(r => r.Source))
            {
                writer.WriteStartObject(group.Key);
                foreach (var row in group)
                {
                    writer.WriteString(row.Key, row.Value);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Raw device values read: {Count}")]
    private static partial void LogRead(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading raw device values failed")]
    private static partial void LogFailed(ILogger logger, Exception error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Raw device values exported as {Format}")]
    private static partial void LogExported(ILogger logger, string format);
}
