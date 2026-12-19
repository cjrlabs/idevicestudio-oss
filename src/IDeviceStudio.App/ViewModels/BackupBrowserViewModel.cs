using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Backup;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

/// <summary>A row of "Backups on this computer".</summary>
public sealed partial class BackupRowViewModel(BackupSummary summary, IDeviceStudio.Core.Devices.IDeviceCatalog catalog) : ObservableObject
{
    /// <summary>The inline "really delete?" question is open.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    public partial bool IsConfirmingDelete { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActions))]
    public partial bool IsDeleting { get; set; }

    public bool ShowActions => !IsConfirmingDelete && !IsDeleting;

    private static readonly CompositeFormat s_subtitleFormat = CompositeFormat.Parse(Strings.BackupRowSubtitleFormat);

    public BackupSummary Summary { get; } = summary;

    public string Title => Summary.DeviceName ?? catalog.Find(Summary.ProductType)?.ShortName ?? Summary.ProductType ?? Summary.Udid;

    public string Subtitle => string.Format(
        CultureInfo.CurrentCulture,
        s_subtitleFormat,
        catalog.Find(Summary.ProductType)?.ShortName ?? Summary.ProductType ?? "–",
        Summary.ProductVersion ?? "–",
        Summary.LastBackup?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? "–");

    public bool IsEncrypted => Summary.IsEncrypted;
}

/// <summary>A contact in the list. Personal data: shown, never logged.</summary>
public sealed class ContactRowViewModel(Contact contact)
{
    public Contact Contact { get; } = contact;

    public string Name => Contact.DisplayName;

    public string Detail => string.Join(" · ", new[] { Contact.Phones.Count > 0 ? Contact.Phones[0].Value : null, Contact.Emails.Count > 0 ? Contact.Emails[0].Value : null, Contact.Organization }
        .Where(v => !string.IsNullOrWhiteSpace(v)));
}

/// <summary>A domain (area) of the backup in the left list.</summary>
public sealed class BackupDomainViewModel(string domain, string title, string subtitle, int order)
{
    public string Domain { get; } = domain;

    public string Title { get; } = title;

    public string Subtitle { get; } = subtitle;

    internal int Order { get; } = order;
}

/// <summary>A folder or file in the right list.</summary>
public sealed class BackupItemViewModel(string name, string path, bool isFolder, long size, DateTimeOffset? modified, BackupEntry? entry)
{
    public string Name { get; } = name;

    /// <summary>Path inside the domain (or the domain-relative path of a search hit).</summary>
    public string Path { get; } = path;

    public bool IsFolder { get; } = isFolder;

    public long Size { get; } = size;

    public BackupEntry? Entry { get; } = entry;

    public string SizeText => FirmwareDownloadViewModel.FormatBytes(Size);

    public string ModifiedText => modified?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? string.Empty;
}

/// <summary>
/// Browses one backup: areas on the left, a folder view on the right, search, export. File names are personal
/// data: they are shown, never logged.
/// </summary>
public sealed partial class BackupBrowserViewModel : ViewModelBase, IDisposable
{
    private static readonly CompositeFormat s_domainFormat = CompositeFormat.Parse(Strings.BackupDomainSubtitleFormat);
    private static readonly CompositeFormat s_exportedFormat = CompositeFormat.Parse(Strings.BackupExportedFormat);
    private static readonly CompositeFormat s_exportingFormat = CompositeFormat.Parse(Strings.BackupExportingFormat);
    private static readonly CompositeFormat s_contactsFormat = CompositeFormat.Parse(Strings.ContactsSummaryFormat);
    private static readonly CompositeFormat s_contactsFileFormat = CompositeFormat.Parse(Strings.ContactsFileNameFormat);
    private static readonly CompositeFormat s_contactsExportedFormat = CompositeFormat.Parse(Strings.ContactsExportedFormat);

    private readonly IBackupBrowser _browser;
    private readonly ILogger _logger;
    private IBackupArchive? _archive;
    private Dictionary<string, List<BackupEntry>> _byDomain = new(StringComparer.Ordinal);
    private CancellationTokenSource? _exportCts;

    private readonly IContactReader _contacts;

    public BackupBrowserViewModel(BackupRowViewModel backup, IBackupBrowser browser, IContactReader contacts, ILogger logger)
    {
        Backup = backup;
        _browser = browser;
        _contacts = contacts;
        _logger = logger;
        NeedsPassword = backup.IsEncrypted;
    }

    public event EventHandler? Closed;

    public BackupRowViewModel Backup { get; }

    /// <summary>Set by the view: asks for a target folder.</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    public partial bool NeedsPassword { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    [NotifyCanExecuteChangedFor(nameof(OpenCommand))]
    public partial bool IsLoading { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial UserError? Error { get; private set; }

    public bool HasError => Error is not null;

    public bool ShowContent => !NeedsPassword && !IsLoading && _archive is not null;

    public bool ShowFiles => ShowContent && !IsContactsView;

    // ---- Contacts ----

    /// <summary>Set by the view: asks where to save (suggested file name, extension without dot).</summary>
    public Func<string, string, Task<string?>>? PickSaveFile { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShowContacts))]
    public partial bool HasContacts { get; private set; }

    public bool CanShowContacts => HasContacts && !IsContactsView;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFiles), nameof(CanShowContacts))]
    public partial bool IsContactsView { get; private set; }

    [ObservableProperty]
    public partial bool IsLoadingContacts { get; private set; }

    public ObservableCollection<ContactRowViewModel> Contacts { get; } = [];

    [ObservableProperty]
    public partial string? ContactsSummary { get; private set; }

    private IReadOnlyList<Contact> _contactList = [];

    [RelayCommand]
    private async Task ShowContactsAsync()
    {
        if (_archive is null)
        {
            return;
        }

        IsContactsView = true;
        ExportMessage = null;
        if (_contactList.Count > 0)
        {
            return;
        }

        IsLoadingContacts = true;
        Error = null;
        try
        {
            _contactList = await _contacts.ReadAsync(_archive).ConfigureAwait(true);
            Contacts.Clear();
            foreach (var contact in _contactList)
            {
                Contacts.Add(new ContactRowViewModel(contact));
            }

            ContactsSummary = string.Format(CultureInfo.CurrentCulture, s_contactsFormat, _contactList.Count);
            LogContactsRead(_logger, _contactList.Count);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or InvalidOperationException)
        {
            Error = UserError.From(Strings.ContactsReadFailed, ex);
            LogContactsFailed(_logger, ex);
        }
        finally
        {
            IsLoadingContacts = false;
        }
    }

    [RelayCommand]
    private void ShowFilesView() => IsContactsView = false;

    [RelayCommand]
    private Task ExportVCardAsync() => ExportContactsAsync("vcf", Backup.Title, IDeviceStudio.Backup.Contacts.ContactExport.ToVCard);

    [RelayCommand]
    private Task ExportCsvAsync() => ExportContactsAsync("csv", Backup.Title, IDeviceStudio.Backup.Contacts.ContactExport.ToCsv);

    private async Task ExportContactsAsync(string extension, string name, Func<IEnumerable<Contact>, string> format)
    {
        if (_contactList.Count == 0 || PickSaveFile is null)
        {
            return;
        }

        var path = await PickSaveFile(Safe(string.Format(CultureInfo.CurrentCulture, s_contactsFileFormat, name)) + "." + extension, extension).ConfigureAwait(true);
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            // UTF-8 with BOM for CSV so Excel shows umlauts; vCard without.
            await File.WriteAllTextAsync(path, format(_contactList), new UTF8Encoding(encoderShouldEmitUTF8Identifier: extension == "csv")).ConfigureAwait(true);
            ExportMessage = string.Format(CultureInfo.CurrentCulture, s_contactsExportedFormat, _contactList.Count, path);
            LogContactsExported(_logger, _contactList.Count, extension);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = UserError.From(Strings.BackupExportFailed, ex);
        }
    }

    public ObservableCollection<BackupDomainViewModel> Domains { get; } = [];

    [ObservableProperty]
    public partial BackupDomainViewModel? SelectedDomain { get; set; }

    /// <summary>Folder inside the selected domain; "" is its root.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanGoUp), nameof(LocationText))]
    public partial string CurrentFolder { get; private set; } = string.Empty;

    public bool CanGoUp => CurrentFolder.Length > 0 && !IsSearching;

    public string LocationText => IsSearching ? Strings.BackupSearchResults : (SelectedDomain?.Title ?? string.Empty) + (CurrentFolder.Length > 0 ? " / " + CurrentFolder.Replace("/", " / ", StringComparison.Ordinal) : string.Empty);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearching), nameof(CanGoUp), nameof(LocationText))]
    public partial string SearchText { get; set; } = string.Empty;

    public bool IsSearching => SearchText.Trim().Length >= 2;

    public ObservableCollection<BackupItemViewModel> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExportText))]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    public partial BackupItemViewModel? SelectedItem { get; set; }

    public string ExportText => SelectedItem is null ? Strings.BackupExportArea : Strings.BackupExportSelection;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExportMessage))]
    public partial string? ExportMessage { get; private set; }

    public bool HasExportMessage => ExportMessage is not null;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    public partial bool IsExporting { get; private set; }

    /// <summary>Opens unencrypted backups right away.</summary>
    public Task StartAsync() => NeedsPassword ? Task.CompletedTask : OpenAsync();

    private bool CanOpen => !IsLoading && (!Backup.IsEncrypted || Password.Length > 0);

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private async Task OpenAsync()
    {
        var password = Backup.IsEncrypted ? Password : null;
        Password = string.Empty;
        IsLoading = true;
        Error = null;
        try
        {
            _archive = await _browser.OpenAsync(Backup.Summary, password).ConfigureAwait(true);
            NeedsPassword = false;
            BuildDomains();
            HasContacts = _contacts.HasContacts(_archive);
        }
        catch (BackupPasswordException)
        {
            Error = UserError.Plain(Strings.BackupWrongPassword);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Error = UserError.From(Strings.BackupBrowseFailed, ex);
            _logger.LogWarning(ex, "Opening a backup failed");
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(ShowContent));
            OnPropertyChanged(nameof(ShowFiles));
        }
    }

    /// <summary>Stops a running export.</summary>
    public void Dispose() => _exportCts?.Cancel();

    [RelayCommand]
    private void Close()
    {
        Dispose();
        _archive = null;
        _contactList = [];
        Contacts.Clear();
        Items.Clear();
        Domains.Clear();
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private void BuildDomains()
    {
        _byDomain = _archive!.Entries.GroupBy(e => e.Domain, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        Domains.Clear();
        foreach (var domain in _byDomain
            .Select(kv => Describe(kv.Key, kv.Value))
            .OrderBy(d => d.Order)
            .ThenBy(d => d.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            Domains.Add(domain);
        }

        SelectedDomain = Domains.FirstOrDefault();
    }

    private static BackupDomainViewModel Describe(string domain, List<BackupEntry> entries)
    {
        var files = entries.Where(e => e.Kind == BackupEntryKind.File).ToList();
        var subtitle = string.Format(CultureInfo.CurrentCulture, s_domainFormat, files.Count, FirmwareDownloadViewModel.FormatBytes(files.Sum(f => f.Size)));
        static string After(string domain) => domain[(domain.IndexOf('-', StringComparison.Ordinal) + 1)..];
        var (title, order) = domain switch
        {
            "CameraRollDomain" => (Strings.BackupDomainPhotos, 0),
            "MediaDomain" => (Strings.BackupDomainMedia, 1),
            "HomeDomain" => (Strings.BackupDomainHome, 2),
            "HealthDomain" => (Strings.BackupDomainHealth, 3),
            "KeychainDomain" => (Strings.BackupDomainKeychain, 4),
            "WirelessDomain" => (Strings.BackupDomainWireless, 5),
            "SystemPreferencesDomain" => (Strings.BackupDomainSettings, 6),
            "KeyboardDomain" => (Strings.BackupDomainKeyboard, 7),
            "TonesDomain" => (Strings.BackupDomainTones, 8),
            "BooksDomain" => (Strings.BackupDomainBooks, 9),
            _ when domain.StartsWith("AppDomain-", StringComparison.Ordinal) => (After(domain), 20),
            _ when domain.StartsWith("AppDomainGroup-", StringComparison.Ordinal) => (After(domain), 21),
            _ when domain.StartsWith("AppDomainPlugin-", StringComparison.Ordinal) => (After(domain), 22),
            _ => (domain, 30),
        };
        return new BackupDomainViewModel(domain, title, subtitle, order);
    }

    partial void OnSelectedDomainChanged(BackupDomainViewModel? value)
    {
        SearchText = string.Empty;
        CurrentFolder = string.Empty;
        Refresh();
    }

    partial void OnSearchTextChanged(string value) => Refresh();

    partial void OnCurrentFolderChanged(string value) => Refresh();

    [RelayCommand]
    private void GoUp()
    {
        var slash = CurrentFolder.LastIndexOf('/');
        CurrentFolder = slash < 0 ? string.Empty : CurrentFolder[..slash];
    }

    /// <summary>Double-click / Enter on a row: open folders.</summary>
    [RelayCommand]
    private void Activate(BackupItemViewModel? item)
    {
        if (item is { IsFolder: true })
        {
            SearchText = string.Empty;
            CurrentFolder = item.Path;
        }
    }

    private void Refresh()
    {
        Items.Clear();
        SelectedItem = null;
        if (SelectedDomain is null || !_byDomain.TryGetValue(SelectedDomain.Domain, out var entries))
        {
            return;
        }

        if (IsSearching)
        {
            var term = SearchText.Trim();
            foreach (var e in entries.Where(e => e.Kind == BackupEntryKind.File && e.RelativePath.Contains(term, StringComparison.OrdinalIgnoreCase)).Take(2000))
            {
                Items.Add(new BackupItemViewModel(e.RelativePath, e.RelativePath, false, e.Size, e.Modified, e));
            }

            return;
        }

        // Children of the current folder; folders are derived from file paths (not every folder is listed).
        var prefix = CurrentFolder.Length == 0 ? string.Empty : CurrentFolder + "/";
        var folders = new Dictionary<string, long>(StringComparer.Ordinal);
        var files = new List<BackupItemViewModel>();
        foreach (var e in entries)
        {
            if (e.RelativePath.Length <= prefix.Length || !e.RelativePath.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var rest = e.RelativePath[prefix.Length..];
            var slash = rest.IndexOf('/', StringComparison.Ordinal);
            if (slash >= 0)
            {
                var name = rest[..slash];
                folders[name] = folders.GetValueOrDefault(name) + (e.Kind == BackupEntryKind.File ? e.Size : 0);
            }
            else if (e.Kind == BackupEntryKind.Directory)
            {
                folders.TryAdd(rest, 0);
            }
            else if (e.Kind == BackupEntryKind.File)
            {
                files.Add(new BackupItemViewModel(rest, e.RelativePath, false, e.Size, e.Modified, e));
            }
        }

        foreach (var (name, size) in folders.OrderBy(f => f.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            Items.Add(new BackupItemViewModel(name, prefix + name, true, size, null, null));
        }

        foreach (var file in files.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Items.Add(file);
        }
    }

    private bool CanExport => !IsExporting && (SelectedItem is not null || SelectedDomain is not null);

    /// <summary>Exports the selected file or folder, or the whole area when nothing is selected.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (_archive is null || SelectedDomain is null || PickFolder is null || !_byDomain.TryGetValue(SelectedDomain.Domain, out var entries))
        {
            return;
        }

        var target = await PickFolder().ConfigureAwait(true);
        if (string.IsNullOrEmpty(target))
        {
            return;
        }

        // Which files, and the path part that is cut off so the export starts at the chosen item.
        List<BackupEntry> files;
        string cut;
        switch (SelectedItem)
        {
            case { IsFolder: false, Entry: { } entry }:
                files = [entry];
                cut = entry.RelativePath.Contains('/', StringComparison.Ordinal) ? entry.RelativePath[..(entry.RelativePath.LastIndexOf('/') + 1)] : string.Empty;
                break;
            case { IsFolder: true } folder:
                files = [.. entries.Where(e => e.Kind == BackupEntryKind.File && e.RelativePath.StartsWith(folder.Path + "/", StringComparison.Ordinal))];
                cut = folder.Path.Contains('/', StringComparison.Ordinal) ? folder.Path[..(folder.Path.LastIndexOf('/') + 1)] : string.Empty;
                break;
            default:
                files = [.. entries.Where(e => e.Kind == BackupEntryKind.File)];
                cut = string.Empty;
                target = Path.Combine(target, Safe(SelectedDomain.Title));
                break;
        }

        IsExporting = true;
        _exportCts = new CancellationTokenSource();
        int done = 0, missing = 0;
        try
        {
            foreach (var file in files)
            {
                ExportMessage = string.Format(CultureInfo.CurrentCulture, s_exportingFormat, done + 1, files.Count);
                var relative = string.Join(Path.DirectorySeparatorChar, file.RelativePath[cut.Length..].Split('/').Select(Safe));
                var path = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                try
                {
                    var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                    await using (output.ConfigureAwait(true))
                    {
                        await _archive.ExtractAsync(file, output, _exportCts.Token).ConfigureAwait(true);
                    }

                    if (file.Modified is { } modified)
                    {
                        File.SetLastWriteTimeUtc(path, modified.UtcDateTime);
                    }

                    done++;
                }
                catch (FileNotFoundException)
                {
                    missing++;
                }
            }

            ExportMessage = string.Format(CultureInfo.CurrentCulture, s_exportedFormat, done, target) + (missing > 0 ? " " + Strings.BackupExportMissing : string.Empty);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = target, UseShellExecute = true })?.Dispose();
        }
        catch (OperationCanceledException)
        {
            ExportMessage = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.Cryptography.CryptographicException or System.ComponentModel.Win32Exception)
        {
            ExportMessage = null;
            Error = UserError.From(Strings.BackupExportFailed, ex);
            _logger.LogWarning(ex, "Exporting from a backup failed after {Done} files", done);
        }
        finally
        {
            IsExporting = false;
            var cts = _exportCts;
            _exportCts = null;
            cts.Dispose();
        }
    }

    /// <summary>Device paths may contain characters Windows does not allow (":" and others).</summary>
    private static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = string.Concat(name.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c)).TrimEnd('.', ' ');
        return safe.Length == 0 ? "_" : safe;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Contacts read from a backup: {Count}")]
    private static partial void LogContactsRead(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading contacts from a backup failed")]
    private static partial void LogContactsFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Information, Message = "Contacts exported: {Count} as {Format}")]
    private static partial void LogContactsExported(ILogger logger, int count, string format);
}
