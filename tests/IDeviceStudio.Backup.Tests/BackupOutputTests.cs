using IDeviceStudio.Core.Backup;

namespace IDeviceStudio.Backup.Tests;

public sealed class BackupOutputTests
{
    // Real redraw from idevicebackup2 (iPhone XR, iOS 18.7), split as the process reader splits it.
    private const string Redraw = "\u001b[u\u001b[1A\u001b[1A\u001b[1A\u001b[2K\rBackup     [################..............]  54%";

    [Fact]
    public void Overall_progress_is_parsed_after_stripping_ansi()
    {
        var line = BackupOutput.StripAnsi(Redraw.Split('\r')[1]);
        Assert.True(BackupOutput.TryParseOverall(line, out var fraction));
        Assert.Equal(0.54, fraction, 3);
        Assert.True(BackupOutput.TryParseOverall("Backup     [##############################] 100%", out var done));
        Assert.Equal(1, done);
    }

    [Fact]
    public void Per_file_lines_are_not_overall_progress()
    {
        Assert.False(BackupOutput.TryParseOverall("           [=>                            ]   4.0%   845.0 KB / 21.3 MB", out _));
        Assert.True(BackupOutput.IsNoise("           [=>                            ]   4.0%   845.0 KB / 21.3 MB"));
        Assert.True(BackupOutput.IsNoise("Receiving  /.b/6/Library/Preferences/com.apple.sms.plist"));
        Assert.True(BackupOutput.IsNoise("Sending    00008101-000A1B2C3D4E5F60/Manifest.db"));
        Assert.False(BackupOutput.IsNoise("Backup Successful."));
    }

    [Theory]
    [InlineData("Status     Receiving files", "Receiving files", BackupPhase.Transferring)]
    [InlineData("Status     Moving 127 files", "Moving 127 files", BackupPhase.Finishing)]
    [InlineData("Status     Removing 1 file", "Removing 1 file", BackupPhase.Finishing)]
    public void Status_lines(string line, string status, BackupPhase phase)
    {
        Assert.Equal(status, BackupOutput.TryParseStatus(line));
        Assert.Equal(phase, BackupOutput.PhaseForStatus(status));
    }

    [Fact]
    public void Empty_status_is_ignored() => Assert.Null(BackupOutput.TryParseStatus("Status     "));

    [Fact]
    public void File_count() => Assert.Equal(645, BackupOutput.TryParseFileCount("Received 645 files from device."));

    [Fact]
    public void Udids_are_redacted()
    {
        Assert.Equal("Sending    <udid>/Manifest.db", BackupOutput.Redact("Sending    00008101-000A1B2C3D4E5F60/Manifest.db"));
        Assert.Equal("device <udid>", BackupOutput.Redact("device 0123456789abcdef0123456789abcdef01234567"));
    }

    [Fact]
    public void Password_outcomes_from_real_output()
    {
        Assert.Equal(PasswordOutcome.Succeeded, BackupOutput.PasswordOutcomeFor(["Negotiated Protocol Version 2.1", "Backup encryption has been enabled successfully."]));
        Assert.Equal(PasswordOutcome.Succeeded, BackupOutput.PasswordOutcomeFor(["Backup encryption password has been changed successfully."]));
        Assert.Equal(PasswordOutcome.WrongPassword, BackupOutput.PasswordOutcomeFor(["ErrorCode 207: Invalid password (MBErrorDomain/207)", "Could not disable backup encryption."]));
        Assert.Equal(PasswordOutcome.AlreadyInState, BackupOutput.PasswordOutcomeFor(["ERROR: Backup encryption is already enabled. Aborting."]));
        Assert.Equal(PasswordOutcome.AlreadyInState, BackupOutput.PasswordOutcomeFor(["ERROR: Backup encryption is not enabled so can't change password. Aborting."]));
        Assert.Equal(PasswordOutcome.Failed, BackupOutput.PasswordOutcomeFor(["Could not perform backup protocol version exchange, error code -1"]));
        Assert.True(BackupOutput.IsTransient(["Could not perform backup protocol version exchange, error code -1"]));
    }

    [Fact]
    public void Echoed_passwords_are_redacted()
    {
        Assert.Equal("Backup password: <redacted>", BackupOutput.RedactPassword("Backup password: secret123"));
        Assert.Equal("ErrorCode 207: Invalid password (MBErrorDomain/207)", BackupOutput.RedactPassword("ErrorCode 207: Invalid password (MBErrorDomain/207)"));
        Assert.Equal("Backup Successful.", BackupOutput.RedactPassword("Backup Successful."));
    }

    [Fact]
    public void Restore_arguments_full_restore_without_copy()
    {
        Assert.Equal(["-u", "abc", "restore", "--system", "--settings", @"C:\B"], IdeviceBackupRunner.RestoreArguments(new RestoreBackupRequest("abc", @"C:\B", null, null), @"C:\B"));
        Assert.Equal(["-u", "abc", "-s", "def", "restore", "--system", "--settings", @"C:\B"], IdeviceBackupRunner.RestoreArguments(new RestoreBackupRequest("abc", @"C:\B", "def", "pw"), @"C:\B"));
        Assert.DoesNotContain("pw", new RestoreBackupRequest("abc", "x", null, "pw").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Arguments_target_the_device() => Assert.Equal(["-u", "abc", "backup", @"C:\B"], IdeviceBackupRunner.Arguments(new BackupRequest("abc", @"C:\B"), @"C:\B"));
}
