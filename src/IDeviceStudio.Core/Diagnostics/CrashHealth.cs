namespace IDeviceStudio.Core.Diagnostics;

public enum CrashHealthLevel
{
    /// <summary>No kernel panics in the window.</summary>
    Good,

    /// <summary>A single panic, or several with different causes.</summary>
    Notice,

    /// <summary>Several panics with the same cause: likely hardware.</summary>
    Problem,
}

/// <summary>Counts of the last <see cref="CrashHealth.Window"/> and what they suggest.</summary>
public sealed record CrashHealthSummary(
    int AppCrashes,
    int KernelPanics,
    int LowMemory,
    int ResourceLimits,
    CrashHealthLevel Level,
    CrashHint? RepeatedPanic,
    int RepeatedPanicCount);

/// <summary>
/// Turns the report list into a short health statement. Kernel panics are the signal: a single one
/// happens, the same cause over and over points to a part. App crashes, Jetsam and resource reports
/// are counted but never make the device look broken.
/// </summary>
public static class CrashHealth
{
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    /// <summary>Same-cause panics from this count on are reported as a problem.</summary>
    public const int RepeatThreshold = 2;

    /// <summary>Panics older than this are not opened to find their cause.</summary>
    public static IEnumerable<CrashReport> RecentPanics(IEnumerable<CrashReport> reports, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reports);
        return reports.Where(r => r.Kind == CrashReportKind.KernelPanic && IsRecent(r, now));
    }

    /// <summary>Counts and level for the window ending at <paramref name="now"/>.</summary>
    /// <param name="reports">All listed reports; only problem kinds inside the window count.</param>
    /// <param name="panicHints">Analysed cause per report path; panics missing here count as unknown.</param>
    /// <param name="now">End of the window.</param>
    public static CrashHealthSummary Assess(IEnumerable<CrashReport> reports, IReadOnlyDictionary<string, CrashHint> panicHints, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(panicHints);

        var recent = reports.Where(r => IsRecent(r, now)).ToList();
        var panics = recent.Where(r => r.Kind == CrashReportKind.KernelPanic).ToList();

        // Generic panics say nothing about a specific part; they never form a "same cause" group.
        var repeated = panics
            .Select(p => panicHints.TryGetValue(p.Path, out var hint) ? hint : CrashHint.PanicGeneric)
            .Where(h => h != CrashHint.PanicGeneric)
            .GroupBy(h => h)
            .OrderByDescending(g => g.Count())
            .FirstOrDefault(g => g.Count() >= RepeatThreshold);

        var level = repeated is not null ? CrashHealthLevel.Problem
            : panics.Count > 0 ? CrashHealthLevel.Notice
            : CrashHealthLevel.Good;

        return new CrashHealthSummary(
            recent.Count(r => r.Kind == CrashReportKind.AppCrash),
            panics.Count,
            recent.Count(r => r.Kind == CrashReportKind.Memory),
            recent.Count(r => r.Kind == CrashReportKind.Resource),
            level,
            repeated?.Key,
            repeated?.Count() ?? 0);
    }

    private static bool IsRecent(CrashReport report, DateTimeOffset now)
        => report.Time is { } time && now - time <= Window;
}
