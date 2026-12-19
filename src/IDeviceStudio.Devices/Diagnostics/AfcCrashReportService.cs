using IDeviceStudio.Core.Diagnostics;
using IDeviceStudio.Devices.Management;
using IDeviceStudio.Native;

namespace IDeviceStudio.Devices.Diagnostics;

/// <summary>Crash reports via com.apple.crashreportmover + com.apple.crashreportcopymobile (AFC).</summary>
public sealed class AfcCrashReportService : ICrashReportService
{
    /// <summary>The viewer shows at most this much; export always copies whole files.</summary>
    internal const int MaxViewBytes = 4 * 1024 * 1024;

    private const int MaxDepth = 4;

    private static readonly TimeSpan MoverTimeout = TimeSpan.FromSeconds(30);

    public Task<IReadOnlyList<CrashReport>> ListAsync(string udid, CancellationToken cancellationToken = default)
        => RunAsync<IReadOnlyList<CrashReport>>(udid, moveFirst: true, afc => List(afc, cancellationToken), cancellationToken);

    public Task<CrashReportContent> ReadAsync(string udid, CrashReport report, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        return RunAsync(
            udid,
            moveFirst: false,
            afc =>
            {
                var content = afc.ReadPrefix(report.Path, MaxViewBytes);
                return new CrashReportContent(CrashReportClassifier.FormatText(content), CrashAnalyzer.Analyze(report, content));
            },
            cancellationToken);
    }

    public Task<int> ExportAsync(string udid, IReadOnlyList<CrashReport> reports, string folder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentException.ThrowIfNullOrEmpty(folder);
        return RunAsync(
            udid,
            moveFirst: false,
            afc =>
            {
                Directory.CreateDirectory(folder);
                var written = 0;
                foreach (var report in reports)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var target = UniquePath(folder, report);
                    try
                    {
                        using var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        afc.CopyTo(report.Path, file, cancellationToken);
                    }
                    catch
                    {
                        File.Delete(target);
                        throw;
                    }

                    written++;
                }

                return written;
            },
            cancellationToken);
    }

    public Task DeleteAsync(string udid, IReadOnlyList<CrashReport> reports, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reports);
        return RunAsync(
            udid,
            moveFirst: false,
            afc =>
            {
                foreach (var report in reports)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        afc.Remove(report.Path);
                    }
                    catch (AfcException ex) when (ex.Error == AfcError.ObjectNotFound)
                    {
                        // Already gone: that is what the user wanted.
                    }
                }

                return 0;
            },
            cancellationToken);
    }

    private static List<CrashReport> List(AfcClient afc, CancellationToken cancellationToken)
    {
        var reports = new List<CrashReport>();
        Walk(afc, "/", 0, reports, cancellationToken);
        reports.Sort((a, b) => Nullable.Compare(b.Time, a.Time));
        return reports;
    }

    private static void Walk(AfcClient afc, string path, int depth, List<CrashReport> reports, CancellationToken cancellationToken)
    {
        foreach (var name in afc.ListDirectory(path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var full = path == "/" ? "/" + name : path + "/" + name;
            AfcFileInfo info;
            try
            {
                info = afc.GetFileInfo(full);
            }
            catch (AfcException ex) when (ex.Error is AfcError.ObjectNotFound or AfcError.PermDenied)
            {
                continue; // Moved or protected while listing.
            }

            if (info.IsDirectory)
            {
                if (depth < MaxDepth)
                {
                    Walk(afc, full, depth + 1, reports, cancellationToken);
                }

                continue;
            }

            byte[] head = [];
            if (CrashReportClassifier.HasHeader(name) && info.Size > 0)
            {
                try
                {
                    head = afc.ReadPrefix(full, CrashReportClassifier.HeaderBytes);
                }
                catch (AfcException)
                {
                    // Unreadable header: classify by name only.
                }
            }

            reports.Add(CrashReportClassifier.Classify(full, info.Size, info.Modified, head));
        }
    }

    /// <summary>Flattens sub folders into the name ("Retired_x.ips") and never overwrites.</summary>
    private static string UniquePath(string folder, CrashReport report)
    {
        var relative = report.Path.TrimStart('/').Replace('/', '_');
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            relative = relative.Replace(c, '_');
        }

        var target = Path.Combine(folder, relative);
        var stem = Path.GetFileNameWithoutExtension(relative);
        var extension = Path.GetExtension(relative);
        for (var i = 2; File.Exists(target); i++)
        {
            target = Path.Combine(folder, $"{stem} ({i}){extension}");
        }

        return target;
    }

    private static Task<T> RunAsync<T>(string udid, bool moveFirst, Func<AfcClient, T> action, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(udid);
        return Task.Run(
            () =>
            {
                using var device = NativeDevice.Open(udid);
                LockdownClient lockdown;
                try
                {
                    lockdown = LockdownClient.Connect(device, LockdownProbe.Label);
                }
                catch (LockdownException ex) when (ex.Error.IsPairingProblem())
                {
                    throw new InvalidOperationException("The device does not trust this computer.", ex);
                }

                using (lockdown)
                {
                    if (moveFirst)
                    {
                        // Best effort: without the move the newest reports may be missing, the rest still lists.
                        try
                        {
                            _ = CrashReportMover.Move(device, lockdown, MoverTimeout, cancellationToken);
                        }
                        catch (Exception ex) when (ex is LockdownException or ServiceException)
                        {
                        }
                    }

                    using var afc = AfcClient.Start(device, lockdown, CrashReportMover.CopyServiceName);
                    return action(afc);
                }
            },
            cancellationToken);
    }
}
