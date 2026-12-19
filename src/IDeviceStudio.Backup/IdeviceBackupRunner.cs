using System.Diagnostics;
using IDeviceStudio.Core.Backup;
using IDeviceStudio.Native;

namespace IDeviceStudio.Backup;

/// <summary>
/// idevicebackup2 as a separate process (LGPL tool, never linked). It draws a terminal UI with ANSI codes and
/// '\r'; the process reader splits on '\r' and '\n', so every redraw arrives as single lines.
/// </summary>
public sealed class IdeviceBackupRunner : IBackupRunner
{
    private readonly string _executable;

    /// <param name="executable">Path of idevicebackup2.exe (shipped next to the app).</param>
    public IdeviceBackupRunner(string executable) => _executable = executable;

    public Task<BackupResult> BackupAsync(BackupRequest request, IProgress<BackupProgress>? progress, Action<string>? output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Directory.CreateDirectory(request.Directory);
        var directory = ShortPath.ForNativeTool(request.Directory);
        return RunAsync(Arguments(request, directory), directory, null, "Backup Successful", progress, output, cancellationToken);
    }

    public Task<BackupResult> RestoreAsync(RestoreBackupRequest request, IProgress<BackupProgress>? progress, Action<string>? output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var directory = ShortPath.ForNativeTool(request.Directory);
        return RunAsync(RestoreArguments(request, directory), directory, request.Password, "Restore Successful", progress, output, cancellationToken);
    }

    private async Task<BackupResult> RunAsync(IReadOnlyList<string> arguments, string directory, string? password, string successMarker, IProgress<BackupProgress>? progress, Action<string>? output, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            WorkingDirectory = directory,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        if (password is not null)
        {
            start.Environment["BACKUP_PASSWORD"] = password;
        }

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var gate = new Lock();
        string? lastError = null;
        int? files = null;
        var succeeded = false;
        var phase = BackupPhase.Preparing;
        double? fraction = null;
        string? lastStatus = null;

        void Report() => progress?.Report(new BackupProgress(phase, fraction));

        void OnLine(string? raw)
        {
            if (raw is null)
            {
                return;
            }

            lock (gate)
            {
                var line = BackupOutput.StripAnsi(raw).TrimEnd();
                if (line.Length == 0)
                {
                    return;
                }

                if (BackupOutput.TryParseOverall(line, out var overall))
                {
                    if (phase == BackupPhase.Preparing)
                    {
                        phase = BackupPhase.Transferring;
                    }

                    if (fraction != overall)
                    {
                        fraction = overall;
                        Report();
                    }

                    return;
                }

                if (BackupOutput.TryParseStatus(line) is { } status)
                {
                    if (BackupOutput.PhaseForStatus(status) is { } next && next > phase)
                    {
                        phase = next;
                        Report();
                    }

                    if (status != lastStatus)
                    {
                        lastStatus = status;
                        output?.Invoke(BackupOutput.Redact(status));
                    }

                    return;
                }

                if (BackupOutput.IsNoise(line))
                {
                    return;
                }

                files ??= BackupOutput.TryParseFileCount(line);
                succeeded |= line.StartsWith(successMarker, StringComparison.Ordinal);
                line = BackupOutput.Redact(BackupOutput.RedactPassword(line));
                if (BackupOutput.IsError(line))
                {
                    lastError = line;
                }

                output?.Invoke(line);
            }
        }

        process.OutputDataReceived += (_, e) => OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        Report();
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        process.WaitForExit();
        lock (gate)
        {
            var ok = process.ExitCode == 0 && succeeded;
            return new BackupResult(ok, process.ExitCode, files, ok ? null : lastError);
        }
    }

    public Task<PasswordResult> SetEncryptionAsync(string udid, bool enable, string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        ArgumentException.ThrowIfNullOrEmpty(password);
        return RunPasswordCommandAsync(["-u", udid, "encryption", enable ? "on" : "off"], password, null, cancellationToken);
    }

    public Task<PasswordResult> ChangePasswordAsync(string udid, string oldPassword, string newPassword, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        ArgumentException.ThrowIfNullOrEmpty(oldPassword);
        ArgumentException.ThrowIfNullOrEmpty(newPassword);
        return RunPasswordCommandAsync(["-u", udid, "changepw"], oldPassword, newPassword, cancellationToken);
    }

    /// <summary>Passwords go through the environment (BACKUP_PASSWORD / BACKUP_PASSWORD_NEW), never the command line.</summary>
    private async Task<PasswordResult> RunPasswordCommandAsync(IReadOnlyList<string> arguments, string password, string? newPassword, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var lines = await RunCollectingAsync(arguments, password, newPassword, cancellationToken).ConfigureAwait(false);
            if (attempt == 1 && BackupOutput.IsTransient(lines))
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                continue;
            }

            var outcome = BackupOutput.PasswordOutcomeFor(lines);
            return new PasswordResult(outcome, outcome == PasswordOutcome.Succeeded ? null : lines.LastOrDefault());
        }
    }

    private async Task<List<string>> RunCollectingAsync(IReadOnlyList<string> arguments, string password, string? newPassword, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["BACKUP_PASSWORD"] = password;
        if (newPassword is not null)
        {
            start.Environment["BACKUP_PASSWORD_NEW"] = newPassword;
        }

        using var process = new Process { StartInfo = start };
        var lines = new List<string>();
        var gate = new Lock();

        void OnLine(string? raw)
        {
            if (raw is null)
            {
                return;
            }

            var line = BackupOutput.Redact(BackupOutput.RedactPassword(BackupOutput.StripAnsi(raw).Trim()));
            if (line.Length > 0)
            {
                lock (gate)
                {
                    lines.Add(line);
                }
            }
        }

        process.OutputDataReceived += (_, e) => OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }

        process.WaitForExit();
        lock (gate)
        {
            return [.. lines];
        }
    }

    internal static IReadOnlyList<string> Arguments(BackupRequest request, string directory)
        => ["-u", request.Udid, "backup", directory];

    /// <summary>
    /// --system and --settings: a full restore like Finder/iTunes. No --copy: on Windows it fails for every
    /// subfolder and leaves a partial copy, and the restore only reads the backup (verified, no file changed).
    /// </summary>
    internal static IReadOnlyList<string> RestoreArguments(RestoreBackupRequest request, string directory)
    {
        List<string> args = ["-u", request.Udid];
        if (request.SourceUdid is { } source && source != request.Udid)
        {
            args.AddRange(["-s", source]);
        }

        args.AddRange(["restore", "--system", "--settings", directory]);
        return args;
    }
}
