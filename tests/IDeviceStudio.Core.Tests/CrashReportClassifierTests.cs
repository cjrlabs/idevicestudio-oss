using System.Text;
using IDeviceStudio.Core.Diagnostics;

namespace IDeviceStudio.Core.Tests;

public sealed class CrashReportClassifierTests
{
    private static readonly DateTimeOffset Modified = new(2026, 11, 15, 22, 6, 36, TimeSpan.Zero);

    // Header lines as seen on iPad mini 5 (iOS 26.7.2); ids replaced.
    private const string DiskWrites = """{"duration_ms":"4438355","bug_type":"145","os_version":"iPhone OS 26.7.2 (23H128)","incident_id":"X","timestamp":"2026-11-15 23:06:36.00 +0100","app_name":"lsd","name":"lsd"}""";
    private const string Jetsam = """{"bug_type":"298","timestamp":"2026-11-15 03:47:36.00 -0800","os_version":"iPhone OS 26.7.2 (23H128)","roots_installed":0,"incident_id":"X"}""";
    private const string Stacks = """{"bug_type":"288","timestamp":"2026-11-15 14:11:24.00 +0100","os_version":"iPhone OS 26.7.2 (23H128)","roots_installed":0,"incident_id":"X"}""";
    private const string AppCrash = """{"app_name":"MobileSafari","timestamp":"2026-11-20 08:01:02.00 +0100","bug_type":"309","os_version":"iPhone OS 26.7.2 (23H128)","name":"MobileSafari","bundleID":"com.apple.mobilesafari"}""";
    private const string Panic = """{"bug_type":"210","timestamp":"2026-11-18 10:00:00.00 +0100","os_version":"iPhone OS 26.7.2 (23H128)"}""";

    private static byte[] Head(string header, string body = "{\n  \"a\" : 1\n}") => Encoding.UTF8.GetBytes(header + "\n" + body);

    [Fact]
    public void Resource_report_uses_header_name_and_time()
    {
        var report = CrashReportClassifier.Classify("/lsd.diskwrites_resource-2026-11-15-230636.ips", 59094, Modified, Head(DiskWrites));

        Assert.Equal(CrashReportKind.Resource, report.Kind);
        Assert.Equal("lsd", report.Process);
        Assert.Equal(new DateTimeOffset(2026, 11, 15, 23, 6, 36, TimeSpan.FromHours(1)), report.Time);
        Assert.Equal("iPhone OS 26.7.2 (23H128)", report.OsVersion);
        Assert.Equal("lsd.diskwrites_resource-2026-11-15-230636.ips", report.FileName);
        Assert.True(report.IsProblem);
    }

    [Fact]
    public void Jetsam_in_subfolder_is_memory_with_its_own_offset()
    {
        var report = CrashReportClassifier.Classify("/Retired/JetsamEvent-2026-11-15-034736.ips", 1, Modified, Head(Jetsam));

        Assert.Equal(CrashReportKind.Memory, report.Kind);
        Assert.Equal("JetsamEvent", report.Process);
        Assert.Equal(TimeSpan.FromHours(-8), report.Time!.Value.Offset);
        Assert.Equal("JetsamEvent-2026-11-15-034736.ips", report.FileName);
    }

    [Fact]
    public void App_crash_uses_process_name()
    {
        var report = CrashReportClassifier.Classify("/MobileSafari-2026-11-20-080102.ips", 1, Modified, Head(AppCrash));
        Assert.Equal(CrashReportKind.AppCrash, report.Kind);
        Assert.Equal("MobileSafari", report.Process);
    }

    [Fact]
    public void Panic_by_bug_type_or_name()
    {
        Assert.Equal(CrashReportKind.KernelPanic, CrashReportClassifier.Classify("/panic-full-2026-11-18-100000.0002.ips", 1, Modified, Head(Panic)).Kind);
        Assert.Equal(CrashReportKind.KernelPanic, CrashReportClassifier.Classify("/panic-full-2026-11-18-100000.ips", 1, Modified).Kind);
    }

    [Theory]
    [InlineData("/stacks-2026-11-15-141124.ips", "stacks")]
    [InlineData("/SiriSearchFeedback-2026-11-21-095147.ips", "SiriSearchFeedback")]
    [InlineData("/OTAUpdate-2026-11-16-04-42-17.ips", "OTAUpdate")]
    [InlineData("/DiagnosticLogs/Search/spotlight_heartbeat_last.log", "spotlight_heartbeat_last")]
    public void System_logs_are_other(string path, string process)
    {
        var report = CrashReportClassifier.Classify(path, 1, Modified, path.Contains("stacks", StringComparison.Ordinal) ? Head(Stacks) : default);
        Assert.Equal(CrashReportKind.Other, report.Kind);
        Assert.Equal(process, report.Process);
        Assert.False(report.IsProblem);
    }

    [Fact]
    public void Without_header_falls_back_to_name_and_modified_time()
    {
        var report = CrashReportClassifier.Classify("/Retired/MyApp-2015-01-02-030405.crash.synced", 1, Modified);
        Assert.Equal(CrashReportKind.AppCrash, report.Kind);
        Assert.Equal("MyApp", report.Process);
        Assert.Equal(Modified, report.Time);

        var resource = CrashReportClassifier.Classify("/com.example.app.cpu_resource-2026-01-01-000000.ips", 1, Modified);
        Assert.Equal(CrashReportKind.Resource, resource.Kind);
        Assert.Equal("com.example.app", resource.Process);
    }

    [Fact]
    public void Truncated_or_broken_header_does_not_throw()
    {
        var cut = Encoding.UTF8.GetBytes(AppCrash[..60]);
        var report = CrashReportClassifier.Classify("/MobileSafari-2026-11-20-080102.ips", 1, Modified, cut);
        Assert.Equal("MobileSafari", report.Process);
        Assert.Equal(Modified, report.Time);

        Assert.Equal(CrashReportKind.Other, CrashReportClassifier.Classify("/x.ips", 1, null, "not json"u8).Kind);
    }

    [Fact]
    public void Format_indents_the_json_body_and_keeps_plain_text()
    {
        var text = CrashReportClassifier.FormatText(Encoding.UTF8.GetBytes(Panic + "\n{\"a\":1,\"b\":[2]}"));
        Assert.StartsWith(Panic + "\n{", text, StringComparison.Ordinal);
        Assert.Contains("\"a\": 1", text, StringComparison.Ordinal);

        var readable = CrashReportClassifier.FormatText(Encoding.UTF8.GetBytes(Panic + "\n{\"t\":\"10:39 +0100 Grüße\"}"));
        Assert.Contains("+0100 Grüße", readable, StringComparison.Ordinal);

        Assert.Equal("Incident Identifier: X\n", CrashReportClassifier.FormatText("Incident Identifier: X\n"u8));
        Assert.Equal("{\"cut", CrashReportClassifier.FormatText("{\"cut"u8));
    }

    [Theory]
    [InlineData("2026-11-15 23:06:36.00 +0100", 1)]
    [InlineData("2026-11-15 23:06:36 -0530", -5.5)]
    public void Timestamps_parse_with_offset(string value, double offsetHours)
        => Assert.Equal(TimeSpan.FromHours(offsetHours), CrashReportClassifier.ParseTimestamp(value)!.Value.Offset);
}
