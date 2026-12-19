namespace IDeviceStudio.Core.Backup;

public enum BackupPhase
{
    /// <summary>Started, nothing transferred yet. The device may ask for its passcode (iOS 13+).</summary>
    Preparing,

    /// <summary>Files are coming in; <see cref="BackupProgress.Fraction"/> is the device's overall progress.</summary>
    Transferring,

    /// <summary>Moving and removing files on the computer.</summary>
    Finishing,
}

/// <param name="Phase">What is happening.</param>
/// <param name="Fraction">0–1, the device's overall progress; null while unknown.</param>
public sealed record BackupProgress(BackupPhase Phase, double? Fraction);

/// <param name="Udid">The trusted device.</param>
/// <param name="Directory">Parent folder; the backup goes to Directory\UDID (incremental when one exists).</param>
public sealed record BackupRequest(string Udid, string Directory);

/// <param name="Udid">Target device.</param>
/// <param name="Directory">Parent folder holding Directory\SourceUdid.</param>
/// <param name="SourceUdid">Device the backup comes from; null for the target's own backup.</param>
/// <param name="Password">For encrypted backups; passed through the environment only.</param>
public sealed record RestoreBackupRequest(string Udid, string Directory, string? SourceUdid, string? Password)
{
    /// <summary>Never print the password.</summary>
    public override string ToString() => $"RestoreBackupRequest {{ HasPassword = {Password is not null} }}";
}

/// <param name="Succeeded">idevicebackup2 reported success.</param>
/// <param name="ExitCode">Process exit code.</param>
/// <param name="FileCount">Files received, when reported.</param>
/// <param name="Error">Last error line (redacted) on failure.</param>
public sealed record BackupResult(bool Succeeded, int ExitCode, int? FileCount, string? Error);

/// <summary>Creates backups through mobilebackup2 (idevicebackup2 as a separate process).</summary>
public interface IBackupRunner
{
    /// <param name="request">Device and folder.</param>
    /// <param name="progress">Phase and overall progress.</param>
    /// <param name="output">Redacted output lines for the details log (no file names).</param>
    /// <param name="cancellationToken">Stops the process; the previous complete backup stays usable.</param>
    Task<BackupResult> BackupAsync(BackupRequest request, IProgress<BackupProgress>? progress, Action<string>? output, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces data and settings on the device with the backup; the device restarts afterwards. Destructive:
    /// only after an explicit confirmation and the Find My check (iOS refuses while Find My is on).
    /// </summary>
    Task<BackupResult> RestoreAsync(RestoreBackupRequest request, IProgress<BackupProgress>? progress, Action<string>? output, CancellationToken cancellationToken = default);

    /// <summary>Switches backup encryption on (new password) or off (current password). The device may ask for its passcode.</summary>
    Task<PasswordResult> SetEncryptionAsync(string udid, bool enable, string password, CancellationToken cancellationToken = default);

    /// <summary>Changes the backup password; encryption must be on.</summary>
    Task<PasswordResult> ChangePasswordAsync(string udid, string oldPassword, string newPassword, CancellationToken cancellationToken = default);
}

public enum PasswordOutcome
{
    Succeeded,

    /// <summary>The device rejected the current password (MBErrorDomain 207).</summary>
    WrongPassword,

    /// <summary>Encryption was already on (enable) or off (disable, change).</summary>
    AlreadyInState,

    Failed,
}

/// <param name="Outcome">What happened.</param>
/// <param name="Detail">Last output line (redacted) when it did not succeed.</param>
public sealed record PasswordResult(PasswordOutcome Outcome, string? Detail = null);

/// <summary>An existing backup of one device on this computer.</summary>
/// <param name="Path">Directory\UDID.</param>
/// <param name="LastBackup">End of the last completed backup; null if none completed.</param>
/// <param name="SizeBytes">All files of the backup folder.</param>
/// <param name="IsEncrypted">From Manifest.plist; null if unknown.</param>
public sealed record BackupInfo(string Path, DateTimeOffset? LastBackup, long SizeBytes, bool? IsEncrypted);

/// <summary>Reads what is already backed up. Only dates, size and the encryption flag: Info.plist also holds IMEI and serial.</summary>
public interface IBackupCatalog
{
    /// <returns>Null when there is no backup folder for this device.</returns>
    Task<BackupInfo?> FindAsync(string directory, string udid, CancellationToken cancellationToken = default);
}

public enum BackupEntryKind
{
    File,
    Directory,
    Symlink,
}

/// <summary>One record of Manifest.db. Paths are personal data: show them, never log them.</summary>
/// <param name="FileId">SHA-1 of "domain-relativePath"; the file lives at XX/FileId in the backup folder.</param>
/// <param name="Domain">e.g. CameraRollDomain, AppDomain-com.example.app, HomeDomain.</param>
/// <param name="RelativePath">Path inside the domain.</param>
/// <param name="Kind">File, directory or symlink.</param>
/// <param name="Size">Plain size in bytes (files).</param>
/// <param name="Modified">Last modification on the device, if known.</param>
public sealed record BackupEntry(string FileId, string Domain, string RelativePath, BackupEntryKind Kind, long Size, DateTimeOffset? Modified);

/// <summary>A backup folder on this computer, as listed without a password.</summary>
/// <param name="Path">The Directory\UDID folder.</param>
/// <param name="Udid">Folder name (the device's UDID).</param>
/// <param name="DeviceName">User-chosen name from Manifest.plist. Personal: show, never log.</param>
/// <param name="ProductType">e.g. iPhone11,8.</param>
/// <param name="ProductVersion">iOS version at backup time.</param>
/// <param name="LastBackup">End of the last completed backup.</param>
/// <param name="IsEncrypted">Needs the backup password to browse.</param>
public sealed record BackupSummary(string Path, string Udid, string? DeviceName, string? ProductType, string? ProductVersion, DateTimeOffset? LastBackup, bool IsEncrypted);

/// <summary>The backup password is missing or wrong.</summary>
public sealed class BackupPasswordException(string message) : Exception(message);

/// <summary>An opened backup: all entries in memory, files decrypted on extraction.</summary>
public interface IBackupArchive
{
    BackupSummary Summary { get; }

    IReadOnlyList<BackupEntry> Entries { get; }

    /// <summary>Writes the plain content of a file entry.</summary>
    /// <exception cref="FileNotFoundException">The file is listed but not in the backup folder.</exception>
    Task ExtractAsync(BackupEntry entry, Stream destination, CancellationToken cancellationToken = default);
}

/// <summary>Lists and opens backups (mobilebackup2 format, iOS 10+).</summary>
public interface IBackupBrowser
{
    Task<IReadOnlyList<BackupSummary>> ListAsync(string directory, CancellationToken cancellationToken = default);

    /// <param name="summary">From <see cref="ListAsync"/>.</param>
    /// <param name="password">Needed when <see cref="BackupSummary.IsEncrypted"/>.</param>
    /// <param name="cancellationToken">Stops reading.</param>
    /// <exception cref="BackupPasswordException">Password missing or wrong.</exception>
    /// <exception cref="InvalidDataException">Not a readable backup (old format, damaged).</exception>
    Task<IBackupArchive> OpenAsync(BackupSummary summary, string? password, CancellationToken cancellationToken = default);
}

/// <summary>A labelled value (phone, email, URL). Label is Apple's ("Mobile", "Work" …) or the user's own.</summary>
public sealed record ContactValue(string? Label, string Value);

public sealed record ContactAddress(string? Label, string? Street, string? City, string? Region, string? PostalCode, string? Country);

/// <summary>A contact from the backup's address book. Personal data: show and export, never log.</summary>
public sealed record Contact
{
    public string? Prefix { get; init; }

    public string? GivenName { get; init; }

    public string? MiddleName { get; init; }

    public string? FamilyName { get; init; }

    public string? Suffix { get; init; }

    public string? Nickname { get; init; }

    public string? Organization { get; init; }

    public string? Department { get; init; }

    public string? JobTitle { get; init; }

    public string? Note { get; init; }

    /// <summary>Birthday; <see cref="BirthdayHasYear"/> false when the user stored day and month only.</summary>
    public DateOnly? Birthday { get; init; }

    public bool BirthdayHasYear { get; init; } = true;

    public IReadOnlyList<ContactValue> Phones { get; init; } = [];

    public IReadOnlyList<ContactValue> Emails { get; init; } = [];

    public IReadOnlyList<ContactValue> Urls { get; init; } = [];

    public IReadOnlyList<ContactAddress> Addresses { get; init; } = [];

    /// <summary>JPEG, if the contact has a picture.</summary>
    public byte[]? Photo { get; init; }

    public string DisplayName
    {
        get
        {
            var name = string.Join(' ', new[] { GivenName, MiddleName, FamilyName }.Where(p => !string.IsNullOrWhiteSpace(p)));
            return name.Length > 0 ? name : Organization ?? Nickname ?? (Emails.Count > 0 ? Emails[0].Value : null) ?? (Phones.Count > 0 ? Phones[0].Value : null) ?? string.Empty;
        }
    }
}

/// <summary>Reads contacts from an opened backup (HomeDomain Library/AddressBook).</summary>
public interface IContactReader
{
    /// <summary>True when the backup contains an address book.</summary>
    bool HasContacts(IBackupArchive archive);

    Task<IReadOnlyList<Contact>> ReadAsync(IBackupArchive archive, CancellationToken cancellationToken = default);
}
