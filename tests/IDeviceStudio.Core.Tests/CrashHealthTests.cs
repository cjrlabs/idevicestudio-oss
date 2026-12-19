using IDeviceStudio.Core.Diagnostics;

namespace IDeviceStudio.Core.Tests;

public sealed class CrashHealthTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private static CrashReport R(CrashReportKind kind, int daysAgo, string? name = null)
        => new("/" + (name ?? Guid.NewGuid().ToString()), "f", kind, "p", Now.AddDays(-daysAgo), 1, null);

    private static readonly Dictionary<string, CrashHint> NoHints = [];

    [Fact]
    public void No_panics_is_good_and_old_reports_do_not_count()
    {
        var s = CrashHealth.Assess(
            [R(CrashReportKind.AppCrash, 1), R(CrashReportKind.Memory, 2), R(CrashReportKind.Memory, 3), R(CrashReportKind.Resource, 4), R(CrashReportKind.KernelPanic, 45), R(CrashReportKind.Other, 1)],
            NoHints,
            Now);

        Assert.Equal(CrashHealthLevel.Good, s.Level);
        Assert.Equal((1, 0, 2, 1), (s.AppCrashes, s.KernelPanics, s.LowMemory, s.ResourceLimits));
    }

    [Fact]
    public void Single_panic_or_different_causes_is_notice()
    {
        var one = CrashHealth.Assess([R(CrashReportKind.KernelPanic, 3)], NoHints, Now);
        Assert.Equal(CrashHealthLevel.Notice, one.Level);

        var a = R(CrashReportKind.KernelPanic, 3);
        var b = R(CrashReportKind.KernelPanic, 5);
        var mixed = CrashHealth.Assess([a, b], new Dictionary<string, CrashHint> { [a.Path] = CrashHint.PanicWifi, [b.Path] = CrashHint.PanicThermal }, Now);
        Assert.Equal(CrashHealthLevel.Notice, mixed.Level);
        Assert.Null(mixed.RepeatedPanic);
    }

    [Fact]
    public void Same_cause_twice_is_a_problem()
    {
        var a = R(CrashReportKind.KernelPanic, 1);
        var b = R(CrashReportKind.KernelPanic, 2);
        var c = R(CrashReportKind.KernelPanic, 3);
        var hints = new Dictionary<string, CrashHint>
        {
            [a.Path] = CrashHint.PanicMissingSensors,
            [b.Path] = CrashHint.PanicMissingSensors,
            [c.Path] = CrashHint.PanicWifi,
        };

        var s = CrashHealth.Assess([a, b, c], hints, Now);

        Assert.Equal(CrashHealthLevel.Problem, s.Level);
        Assert.Equal(CrashHint.PanicMissingSensors, s.RepeatedPanic);
        Assert.Equal(2, s.RepeatedPanicCount);
        Assert.Equal(3, s.KernelPanics);
    }

    [Fact]
    public void Generic_panics_never_form_a_same_cause_group()
    {
        var s = CrashHealth.Assess([R(CrashReportKind.KernelPanic, 1), R(CrashReportKind.KernelPanic, 2), R(CrashReportKind.KernelPanic, 3)], NoHints, Now);
        Assert.Equal(CrashHealthLevel.Notice, s.Level);
    }

    [Fact]
    public void Recent_panics_only()
    {
        var recent = CrashHealth.RecentPanics([R(CrashReportKind.KernelPanic, 1), R(CrashReportKind.KernelPanic, 40), R(CrashReportKind.AppCrash, 1)], Now);
        Assert.Single(recent);
    }
}
