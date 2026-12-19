using System.Text;
using IDeviceStudio.Core.Diagnostics;

namespace IDeviceStudio.Core.Tests;

/// <summary>Fixtures are synthetic, shaped like real reports (iOS 15+ JSON, iOS ≤ 14 text, iPad mini 5 iOS 26).</summary>
public sealed class CrashAnalyzerTests
{
    private static CrashReport Report(CrashReportKind kind, string name = "x.ips")
        => new("/" + name, name, kind, "x", null, 1, null);

    private static CrashAnalysis Analyze(CrashReportKind kind, string header, string body)
        => CrashAnalyzer.Analyze(Report(kind), Encoding.UTF8.GetBytes(header + "\n" + body))
           ?? throw new InvalidOperationException("no analysis");

    private static string Fact(CrashAnalysis a, CrashFactKind kind) => a.Facts.Single(f => f.Kind == kind).Value;

    private const string AppJson = """
        {
          "procName" : "MyApp",
          "bundleInfo" : {"CFBundleShortVersionString":"2.1","CFBundleVersion":"345","CFBundleIdentifier":"com.example.myapp"},
          "osVersion" : {"train":"iPhone OS 17.5","build":"21F79","releaseType":"User"},
          "modelCode" : "iPhone14,2",
          "exception" : {"codes":"0x1, 0x10","type":"EXC_BAD_ACCESS","signal":"SIGSEGV","subtype":"KERN_INVALID_ADDRESS at 0x10"},
          "termination" : {"flags":0,"code":11,"namespace":"SIGNAL","indicator":"Segmentation fault: 11"},
          "faultingThread" : 1,
          "threads" : [
            {"id":1,"frames":[{"imageOffset":10,"imageIndex":0}]},
            {"id":2,"triggered":true,"frames":[
              {"imageOffset":4660,"symbol":"-[Foo crash]","imageIndex":1},
              {"imageOffset":255,"imageIndex":0},
              {"imageOffset":1,"imageIndex":9}
            ]}
          ],
          "usedImages" : [{"name":"libsystem_kernel.dylib"},{"name":"MyApp"}]
        }
        """;

    [Fact]
    public void App_crash_json_gives_facts_frames_and_hint()
    {
        var a = Analyze(CrashReportKind.AppCrash, """{"bug_type":"309","name":"MyApp"}""", AppJson);

        Assert.Equal(CrashHint.AppBadAccess, a.Hint);
        Assert.Equal("MyApp", Fact(a, CrashFactKind.Process));
        Assert.Equal("com.example.myapp", Fact(a, CrashFactKind.BundleId));
        Assert.Equal("2.1 (345)", Fact(a, CrashFactKind.AppVersion));
        Assert.Equal("iPhone OS 17.5 (21F79)", Fact(a, CrashFactKind.OsVersion));
        Assert.Equal("EXC_BAD_ACCESS (SIGSEGV) – KERN_INVALID_ADDRESS at 0x10", Fact(a, CrashFactKind.Exception));
        Assert.Equal("SIGNAL 0xb – Segmentation fault: 11", Fact(a, CrashFactKind.Termination));
        Assert.Equal(["MyApp  -[Foo crash]", "libsystem_kernel.dylib + 0xff", "??? + 0x1"], a.Frames);
    }

    [Theory]
    [InlineData("\"code\":2343432205,\"namespace\":\"FRONTBOARD\"", "EXC_CRASH", "SIGKILL", CrashHint.AppWatchdog)]
    [InlineData("\"code\":\"0xdead10cc\",\"namespace\":\"RUNNINGBOARD\"", "EXC_CRASH", "SIGKILL", CrashHint.AppBackgroundLock)]
    [InlineData("\"code\":3221229823,\"namespace\":\"FRONTBOARD\"", "EXC_CRASH", "SIGKILL", CrashHint.AppThermal)]
    [InlineData("\"code\":6,\"namespace\":\"SIGNAL\"", "EXC_CRASH", "SIGABRT", CrashHint.AppAbort)]
    [InlineData("\"code\":5,\"namespace\":\"SIGNAL\"", "EXC_BREAKPOINT", "SIGTRAP", CrashHint.AppRuntimeError)]
    [InlineData("\"code\":2,\"namespace\":\"JETSAM\"", "EXC_CRASH", "SIGKILL", CrashHint.AppResourceLimit)]
    [InlineData("\"code\":1,\"namespace\":\"SIGNAL\"", "EXC_GUARD", "SIGKILL", CrashHint.AppGeneric)]
    public void App_hints_by_termination_code_and_exception(string termination, string type, string signal, CrashHint hint)
    {
        var body = "{\"procName\":\"A\",\"exception\":{\"type\":\"" + type + "\",\"signal\":\"" + signal + "\"},\"termination\":{" + termination + "}}";
        Assert.Equal(hint, Analyze(CrashReportKind.AppCrash, "{\"bug_type\":\"309\"}", body).Hint);
    }

    [Fact]
    public void Legacy_text_crash_log()
    {
        const string text = """
            Incident Identifier: X
            Hardware Model:      iPhone7,2
            Process:             MyApp [1234]
            Identifier:          com.example.myapp
            Version:             1.0 (10)
            OS Version:          iPhone OS 12.5.8 (16H88)

            Exception Type:  EXC_CRASH (SIGABRT)
            Exception Codes: 0x0000000000000000, 0x0000000000000000
            Termination Reason: Namespace SIGNAL, Code 0x6

            Thread 0 name:  Dispatch queue: com.apple.main-thread
            Thread 0 Crashed:
            0   libsystem_kernel.dylib        	0x00000001a1b2c3d4 __pthread_kill + 8
            1   libsystem_pthread.dylib       	0x00000001a1b2c3d5 pthread_kill + 112
            2   MyApp                         	0x0000000100001234 0x100000000 + 4660

            Thread 1:
            0   libsystem_kernel.dylib        	0x00000001a1b2c3d4 mach_msg_trap + 8
            """;
        var a = CrashAnalyzer.Analyze(Report(CrashReportKind.AppCrash, "MyApp-2020-01-01-000000.ips"), Encoding.UTF8.GetBytes("{\"bug_type\":\"109\"}\n" + text))!;

        Assert.Equal(CrashHint.AppAbort, a.Hint);
        Assert.Equal("MyApp", Fact(a, CrashFactKind.Process));
        Assert.Equal("iPhone7,2", Fact(a, CrashFactKind.Model));
        Assert.Equal("EXC_CRASH (SIGABRT)", Fact(a, CrashFactKind.Exception));
        Assert.Equal(3, a.Frames.Count);
        Assert.Equal("libsystem_kernel.dylib  __pthread_kill + 8", a.Frames[0]);
    }

    [Fact]
    public void Legacy_watchdog_code_in_termination_reason()
    {
        const string text = "Exception Type:  EXC_CRASH (SIGKILL)\nTermination Reason: Namespace SPRINGBOARD, Code 0x8badf00d\n";
        Assert.Equal(CrashHint.AppWatchdog, CrashAnalyzer.Analyze(Report(CrashReportKind.AppCrash, "a.crash"), Encoding.UTF8.GetBytes(text))!.Hint);
    }

    private const string Jetsam = """
        {"build":"iPhone OS 26.7.2 (23H128)","product":"iPad11,2","largestProcess":"kernel_task",
         "memoryStatus":{"pageSize":16384,"memoryPages":{}},
         "processes":[
           {"name":"SpringBoard","rpages":9000,"states":["frontmost"]},
           {"name":"SomeDaemon","rpages":1027,"reason":"per-process-limit","states":["daemon","idle"]}
         ]}
        """;

    [Fact]
    public void Jetsam_names_the_killed_process()
    {
        var a = Analyze(CrashReportKind.Memory, """{"bug_type":"298"}""", Jetsam);

        Assert.Equal(CrashHint.MemoryAppLimit, a.Hint);
        Assert.Equal("SomeDaemon", Fact(a, CrashFactKind.KilledProcess));
        Assert.Equal("per-process-limit", Fact(a, CrashFactKind.KillReason));
        Assert.Equal("16 MB", Fact(a, CrashFactKind.MemoryUsed));
        Assert.Equal("kernel_task", Fact(a, CrashFactKind.LargestProcess));
        Assert.Equal("iPad11,2", Fact(a, CrashFactKind.Model));
    }

    [Fact]
    public void Jetsam_without_limit_reason_is_system_pressure()
    {
        var body = Jetsam.Replace("per-process-limit", "vm-pageshortage", StringComparison.Ordinal);
        Assert.Equal(CrashHint.MemorySystemPressure, Analyze(CrashReportKind.Memory, "{\"bug_type\":\"298\"}", body).Hint);
    }

    [Fact]
    public void Resource_report_text()
    {
        const string text = """
            Date/Time:        2026-11-15 21:52:38.180 +0100
            OS Version:       iPhone OS 26.7.2 (Build 23H128)

            Command:          lsd
            Path:             /usr/libexec/lsd
            Event:            disk writes
            Action taken:     none
            Writes:           1084.33 MB of file backed memory dirtied over 4438 seconds (244.31 KB per second average), exceeding limit of 12.43 KB per second over 86400 seconds
            Writes limit:     1073.74 MB
            Hardware model:   iPad11,2
            """;
        var a = Analyze(CrashReportKind.Resource, """{"bug_type":"145"}""", text);

        Assert.Equal(CrashHint.ResourceBackground, a.Hint);
        Assert.Equal("lsd", Fact(a, CrashFactKind.Process));
        Assert.Equal("disk writes", Fact(a, CrashFactKind.Event));
        Assert.Equal("none", Fact(a, CrashFactKind.Action));
        Assert.StartsWith("1084.33 MB", Fact(a, CrashFactKind.Usage), StringComparison.Ordinal);
        Assert.Equal("iPad11,2", Fact(a, CrashFactKind.Model));
    }

    private static CrashAnalysis PanicOf(string panicString)
    {
        var body = "{\"build\":\"iPhone OS 17.5\",\"product\":\"iPhone12,1\",\"panicString\":" + System.Text.Json.JsonSerializer.Serialize(panicString, PanicJson.Default.String) + "}";
        return Analyze(CrashReportKind.KernelPanic, """{"bug_type":"210"}""", body);
    }

    [Fact]
    public void Panic_missing_sensors_names_parts()
    {
        var a = PanicOf("panic(cpu 4 caller 0xfffffff0): SMC PANIC - ASSERTION FAILED\nmissing sensor(s): mic2 prs0 TG0B\nPanicked task 0xffffffe1: 2560 pages, 10 threads: pid 0: kernel_task\n");

        Assert.Equal(CrashHint.PanicMissingSensors, a.Hint);
        Assert.Equal(
            [new MissingSensor("mic2", SensorPart.Microphone), new MissingSensor("prs0", SensorPart.Barometer), new MissingSensor("TG0B", SensorPart.Battery)],
            a.MissingSensors);
        Assert.Equal("mic2, prs0, TG0B", Fact(a, CrashFactKind.MissingSensors));
        Assert.Equal("kernel_task", Fact(a, CrashFactKind.PanicTask));
        Assert.StartsWith("panic(cpu 4", Fact(a, CrashFactKind.PanicMessage), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("panic(cpu 0 caller 0x1): userspace watchdog timeout: no successful checkins from wifid in 180 seconds", CrashHint.PanicWatchdog)]
    [InlineData("panic(cpu 1 caller 0x1): AppleANS2Controller: ANS2 Recoverable Panic", CrashHint.PanicStorage)]
    [InlineData("panic(cpu 1 caller 0x1): SEP Panic: :sks /sks : 0x0001b1c4", CrashHint.PanicSecureEnclave)]
    [InlineData("panic(cpu 2 caller 0x1): thermalmonitord died", CrashHint.PanicThermal)]
    [InlineData("panic(cpu 2 caller 0x1): AppleBCMWLANCore: firmware trap", CrashHint.PanicWifi)]
    [InlineData("panic(cpu 2 caller 0x1): Baseband crashed", CrashHint.PanicBaseband)]
    [InlineData("panic(cpu 2 caller 0x1): Kernel data abort", CrashHint.PanicGeneric)]
    public void Panic_hints(string panicString, CrashHint hint) => Assert.Equal(hint, PanicOf(panicString).Hint);

    [Fact]
    public void Panic_as_plain_text_body()
    {
        var a = Analyze(CrashReportKind.KernelPanic, """{"bug_type":"210"}""", "panic(cpu 0 caller 0x1): missing sensor(s): mic1\n");
        Assert.Equal(CrashHint.PanicMissingSensors, a.Hint);
    }

    [Fact]
    public void System_logs_and_garbage_give_no_analysis_without_throwing()
    {
        Assert.Null(CrashAnalyzer.Analyze(Report(CrashReportKind.Other), "{}"u8));
        Assert.Null(CrashAnalyzer.Analyze(Report(CrashReportKind.Memory), "{\"bug_type\":\"298\"}\nnot json"u8));
        var broken = CrashAnalyzer.Analyze(Report(CrashReportKind.AppCrash), "{\"bug_type\":\"309\"}\n{\"threads\": 5, \"exception\": []}"u8);
        Assert.Equal(CrashHint.AppGeneric, broken!.Hint);
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class PanicJson : System.Text.Json.Serialization.JsonSerializerContext;
