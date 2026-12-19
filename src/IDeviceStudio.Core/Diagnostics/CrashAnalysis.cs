using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IDeviceStudio.Core.Diagnostics;

/// <summary>What most likely happened, in words a user can act on. The app maps each value to a text.</summary>
public enum CrashHint
{
    None,

    // App crashes
    AppBadAccess,
    AppAbort,
    AppRuntimeError,
    AppWatchdog,
    AppBackgroundLock,
    AppThermal,
    AppResourceLimit,
    AppGeneric,

    // Low memory (Jetsam)
    MemoryAppLimit,
    MemorySystemPressure,

    // Resource limits (disk writes, CPU, wakeups)
    ResourceBackground,

    // Kernel panics. Hardware hints are likely causes, never a diagnosis.
    PanicMissingSensors,
    PanicWatchdog,
    PanicThermal,
    PanicStorage,
    PanicSecureEnclave,
    PanicWifi,
    PanicBaseband,
    PanicGeneric,
}

/// <summary>Label of a fact; the app shows a localized label next to the raw value.</summary>
public enum CrashFactKind
{
    Process,
    BundleId,
    AppVersion,
    OsVersion,
    Model,
    Exception,
    Termination,
    KilledProcess,
    KillReason,
    MemoryUsed,
    LargestProcess,
    Event,
    Action,
    Usage,
    PanicTask,
    MissingSensors,
    PanicMessage,
}

public sealed record CrashFact(CrashFactKind Kind, string Value);

/// <summary>Component a panic sensor name usually belongs to (varies by model).</summary>
public enum SensorPart
{
    Unknown,
    Microphone,
    Barometer,
    Battery,
}

public sealed record MissingSensor(string Name, SensorPart Part);

public sealed record CrashAnalysis(
    CrashReportKind Kind,
    CrashHint Hint,
    IReadOnlyList<CrashFact> Facts,
    IReadOnlyList<string> Frames,
    IReadOnlyList<MissingSensor> MissingSensors);

/// <summary>Turns a report's content into an <see cref="CrashAnalysis"/>. Never throws on bad input.</summary>
public static partial class CrashAnalyzer
{
    private const int MaxFrames = 10;
    private const int MaxMessage = 400;

    public static CrashAnalysis? Analyze(CrashReport report, ReadOnlySpan<byte> content)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Kind == CrashReportKind.Other || content.IsEmpty)
        {
            return null;
        }

        var text = Encoding.UTF8.GetString(content);
        var newline = text.IndexOf('\n', StringComparison.Ordinal);
        var body = text.StartsWith('{') && newline >= 0 ? text[(newline + 1)..] : text;

        try
        {
            using var json = TryParse(body);
            var root = json?.RootElement;
            return report.Kind switch
            {
                CrashReportKind.AppCrash => root is { ValueKind: JsonValueKind.Object } r ? AppFromJson(r) : AppFromText(body),
                CrashReportKind.Memory when root is { ValueKind: JsonValueKind.Object } r => Jetsam(r),
                CrashReportKind.Resource => Resource(body),
                CrashReportKind.KernelPanic => Panic(root is { ValueKind: JsonValueKind.Object } r && Str(r, "panicString") is { } p ? p : body),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
        {
            return null;
        }
    }

    // ---------- App crashes ----------

    private static CrashAnalysis AppFromJson(JsonElement root)
    {
        var facts = new List<CrashFact>();
        Add(facts, CrashFactKind.Process, Str(root, "procName"));
        if (root.TryGetProperty("bundleInfo", out var bundle))
        {
            Add(facts, CrashFactKind.BundleId, Str(bundle, "CFBundleIdentifier"));
            var version = Str(bundle, "CFBundleShortVersionString");
            var build = Str(bundle, "CFBundleVersion");
            Add(facts, CrashFactKind.AppVersion, version is null ? build : build is null || build == version ? version : $"{version} ({build})");
        }

        if (root.TryGetProperty("osVersion", out var os))
        {
            var train = Str(os, "train");
            var build = Str(os, "build");
            Add(facts, CrashFactKind.OsVersion, train is null ? null : build is null ? train : $"{train} ({build})");
        }

        Add(facts, CrashFactKind.Model, Str(root, "modelCode"));

        string? type = null, signal = null;
        if (root.TryGetProperty("exception", out var exception))
        {
            type = Str(exception, "type");
            signal = Str(exception, "signal");
            var subtype = Str(exception, "subtype");
            Add(facts, CrashFactKind.Exception, Join(type, signal is null ? null : $"({signal})", subtype is null ? null : $"– {subtype}"));
        }

        ulong? code = null;
        string? ns = null;
        if (root.TryGetProperty("termination", out var termination))
        {
            ns = Str(termination, "namespace");
            code = Num(termination, "code");
            var indicator = Str(termination, "indicator");
            Add(facts, CrashFactKind.Termination, Join(ns, code is { } c ? $"0x{c:x}" : null, indicator is null ? null : $"– {indicator}"));
        }

        var frames = new List<string>();
        if (root.TryGetProperty("threads", out var threads) && threads.ValueKind == JsonValueKind.Array)
        {
            var faulting = (int?)Num(root, "faultingThread");
            JsonElement? thread = null;
            var index = 0;
            foreach (var t in threads.EnumerateArray())
            {
                if (index == faulting || (t.TryGetProperty("triggered", out var trig) && trig.ValueKind == JsonValueKind.True))
                {
                    thread = t;
                    break;
                }

                index++;
            }

            if (thread is { } crashed && crashed.TryGetProperty("frames", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                var images = root.TryGetProperty("usedImages", out var used) && used.ValueKind == JsonValueKind.Array
                    ? used.EnumerateArray().Select(i => Str(i, "name") ?? "???").ToList()
                    : [];
                foreach (var frame in list.EnumerateArray().Take(MaxFrames))
                {
                    var image = Num(frame, "imageIndex") is { } i && (int)i < images.Count ? images[(int)i] : "???";
                    var symbol = Str(frame, "symbol");
                    var offset = Num(frame, "imageOffset");
                    frames.Add(symbol is not null ? $"{image}  {symbol}" : offset is { } o ? $"{image} + 0x{o:x}" : image);
                }
            }
        }

        return new CrashAnalysis(CrashReportKind.AppCrash, AppHint(type, signal, code, ns), facts, frames, []);
    }

    /// <summary>Plain-text crash logs (iOS ≤ 14, bug_type 109).</summary>
    private static CrashAnalysis AppFromText(string body)
    {
        var values = TextFields(body);
        var facts = new List<CrashFact>();
        Add(facts, CrashFactKind.Process, Field(values, "Process") is { } p ? BracketPid().Replace(p, string.Empty) : null);
        Add(facts, CrashFactKind.BundleId, Field(values, "Identifier"));
        Add(facts, CrashFactKind.AppVersion, Field(values, "Version"));
        Add(facts, CrashFactKind.OsVersion, Field(values, "OS Version"));
        Add(facts, CrashFactKind.Model, Field(values, "Hardware Model"));
        var exception = Field(values, "Exception Type");
        Add(facts, CrashFactKind.Exception, Join(exception, Field(values, "Exception Subtype") is { } s ? $"– {s}" : null));
        var termination = Field(values, "Termination Reason");
        Add(facts, CrashFactKind.Termination, termination);

        // "Thread 0 Crashed:" then "0   libsystem_kernel.dylib  0x00000001  __pthread_kill + 8".
        var frames = new List<string>();
        var lines = body.Split('\n');
        var start = Array.FindIndex(lines, l => CrashedThreadHeader().IsMatch(l));
        for (var i = start + 1; start >= 0 && i < lines.Length && frames.Count < MaxFrames; i++)
        {
            var match = TextFrame().Match(lines[i]);
            if (!match.Success)
            {
                break;
            }

            frames.Add($"{match.Groups["image"].Value}  {match.Groups["symbol"].Value.Trim()}");
        }

        ulong? code = termination is not null && HexCode().Match(termination) is { Success: true } m
            ? ulong.Parse(m.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : null;
        var signal = exception is not null && SignalInParens().Match(exception) is { Success: true } sm ? sm.Groups[1].Value : null;
        var type = exception?.Split(' ', 2)[0];
        return new CrashAnalysis(CrashReportKind.AppCrash, AppHint(type, signal, code, termination), facts, frames, []);
    }

    private static CrashHint AppHint(string? type, string? signal, ulong? code, string? ns) => code switch
    {
        0x8badf00d => CrashHint.AppWatchdog,
        0xdead10cc => CrashHint.AppBackgroundLock,
        0xc00010ff => CrashHint.AppThermal,
        _ when ns is not null && ns.Contains("JETSAM", StringComparison.OrdinalIgnoreCase) => CrashHint.AppResourceLimit,
        _ => type switch
        {
            "EXC_BAD_ACCESS" => CrashHint.AppBadAccess,
            "EXC_BREAKPOINT" or "EXC_BAD_INSTRUCTION" => CrashHint.AppRuntimeError,
            "EXC_RESOURCE" => CrashHint.AppResourceLimit,
            "EXC_CRASH" when signal == "SIGABRT" => CrashHint.AppAbort,
            _ => CrashHint.AppGeneric,
        },
    };

    // ---------- Jetsam ----------

    private static CrashAnalysis Jetsam(JsonElement root)
    {
        var facts = new List<CrashFact>();
        var pageSize = root.TryGetProperty("memoryStatus", out var status) && Num(status, "pageSize") is { } ps ? ps : Num(root, "pageSize") ?? 16384;
        var hint = CrashHint.MemorySystemPressure;
        if (root.TryGetProperty("processes", out var processes) && processes.ValueKind == JsonValueKind.Array)
        {
            foreach (var process in processes.EnumerateArray())
            {
                if (Str(process, "reason") is not { } reason)
                {
                    continue;
                }

                Add(facts, CrashFactKind.KilledProcess, Str(process, "name"));
                Add(facts, CrashFactKind.KillReason, reason);
                if (Num(process, "rpages") is { } pages)
                {
                    Add(facts, CrashFactKind.MemoryUsed, FormatMegabytes(pages * pageSize));
                }

                // A single process over its own limit is that process's problem; anything else is the system running low.
                if (reason is "per-process-limit" or "highwater")
                {
                    hint = CrashHint.MemoryAppLimit;
                }
            }
        }

        Add(facts, CrashFactKind.LargestProcess, Str(root, "largestProcess"));
        Add(facts, CrashFactKind.OsVersion, Str(root, "build"));
        Add(facts, CrashFactKind.Model, Str(root, "product"));
        return new CrashAnalysis(CrashReportKind.Memory, hint, facts, [], []);
    }

    // ---------- Resource limits ----------

    private static CrashAnalysis Resource(string body)
    {
        var values = TextFields(body);
        var facts = new List<CrashFact>();
        Add(facts, CrashFactKind.Process, Field(values, "Command"));
        Add(facts, CrashFactKind.Event, Field(values, "Event"));
        Add(facts, CrashFactKind.Action, Field(values, "Action taken"));
        Add(facts, CrashFactKind.Usage, Field(values, "Writes") ?? Field(values, "CPU") ?? Field(values, "Wakeups"));
        Add(facts, CrashFactKind.OsVersion, Field(values, "OS Version"));
        Add(facts, CrashFactKind.Model, Field(values, "Hardware model") ?? Field(values, "Hardware Model"));
        return new CrashAnalysis(CrashReportKind.Resource, CrashHint.ResourceBackground, facts, [], []);
    }

    // ---------- Kernel panics ----------

    private static CrashAnalysis Panic(string panic)
    {
        var facts = new List<CrashFact>();
        var firstLine = panic.TrimStart().Split('\n', 2)[0].Trim();
        Add(facts, CrashFactKind.PanicMessage, firstLine.Length > MaxMessage ? firstLine[..MaxMessage] + "…" : firstLine);

        var task = PanickedTask().Match(panic);
        if (task.Success)
        {
            Add(facts, CrashFactKind.PanicTask, task.Groups[1].Value);
        }

        var sensors = new List<MissingSensor>();
        var missing = MissingSensorList().Match(panic);
        if (missing.Success)
        {
            foreach (var name in missing.Groups[1].Value.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                sensors.Add(new MissingSensor(name, PartOf(name)));
            }

            Add(facts, CrashFactKind.MissingSensors, string.Join(", ", sensors.Select(s => s.Name)));
        }

        var hint = sensors.Count > 0 ? CrashHint.PanicMissingSensors : PanicHint(panic);
        return new CrashAnalysis(CrashReportKind.KernelPanic, hint, facts, [], sensors);
    }

    private static CrashHint PanicHint(string panic)
    {
        if (panic.Contains("watchdog", StringComparison.OrdinalIgnoreCase) || panic.Contains("WDT", StringComparison.Ordinal))
        {
            return CrashHint.PanicWatchdog;
        }

        if (panic.Contains("thermal", StringComparison.OrdinalIgnoreCase))
        {
            return CrashHint.PanicThermal;
        }

        if (panic.Contains("ANS2", StringComparison.Ordinal) || panic.Contains("AppleANS", StringComparison.Ordinal)
            || panic.Contains("NVMe", StringComparison.OrdinalIgnoreCase))
        {
            return CrashHint.PanicStorage;
        }

        if (SepWord().IsMatch(panic))
        {
            return CrashHint.PanicSecureEnclave;
        }

        if (panic.Contains("AppleBCMWLAN", StringComparison.Ordinal) || panic.Contains("wlan", StringComparison.OrdinalIgnoreCase))
        {
            return CrashHint.PanicWifi;
        }

        if (panic.Contains("baseband", StringComparison.OrdinalIgnoreCase))
        {
            return CrashHint.PanicBaseband;
        }

        return CrashHint.PanicGeneric;
    }

    /// <summary>Sensor names as they appear in "missing sensor(s)" panics. The physical location depends on the model.</summary>
    internal static SensorPart PartOf(string sensor) => sensor.ToUpperInvariant() switch
    {
        var s when s.StartsWith("MIC", StringComparison.Ordinal) => SensorPart.Microphone,
        "PRS0" => SensorPart.Barometer,
        var s when s.StartsWith("TG0", StringComparison.Ordinal) => SensorPart.Battery,
        _ => SensorPart.Unknown,
    };

    // ---------- helpers ----------

    private static JsonDocument? TryParse(string body)
    {
        var trimmed = body.TrimStart();
        if (!trimmed.StartsWith('{'))
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(trimmed, new JsonDocumentOptions { AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static ulong? Num(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetUInt64(out var n) => n,
            JsonValueKind.String when value.GetString() is { } s && s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && ulong.TryParse(s.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) => h,
            JsonValueKind.String when ulong.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        };
    }

    /// <summary>"Key:   value" lines of a text report (first occurrence wins).</summary>
    private static Dictionary<string, string> TextFields(string body)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in body.Split('\n'))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || colon > 40 || char.IsWhiteSpace(line[0]))
            {
                continue;
            }

            var value = line[(colon + 1)..].Trim();
            if (value.Length > 0)
            {
                fields.TryAdd(line[..colon].Trim(), value);
            }
        }

        return fields;
    }

    private static string? Field(Dictionary<string, string> fields, string key) => fields.TryGetValue(key, out var v) ? v : null;

    private static void Add(List<CrashFact> facts, CrashFactKind kind, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            facts.Add(new CrashFact(kind, value.Trim()));
        }
    }

    private static string? Join(params string?[] parts)
    {
        var present = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return present.Count == 0 ? null : string.Join(' ', present);
    }

    private static string FormatMegabytes(ulong bytes)
        => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0} MB");

    [GeneratedRegex(@"\s*\[\d+\]$")]
    private static partial Regex BracketPid();

    [GeneratedRegex(@"^Thread \d+ Crashed")]
    private static partial Regex CrashedThreadHeader();

    // "0   libsystem_kernel.dylib        0x00000001a1b2c3d4 __pthread_kill + 8"
    [GeneratedRegex(@"^\d+\s+(?<image>\S+)\s+0x[0-9a-fA-F]+\s+(?<symbol>.+)$")]
    private static partial Regex TextFrame();

    [GeneratedRegex(@"0x([0-9a-fA-F]{6,16})")]
    private static partial Regex HexCode();

    [GeneratedRegex(@"\((SIG[A-Z]+)\)")]
    private static partial Regex SignalInParens();

    // "Panicked task 0xffffffe1a5b4c660: 2560 pages, 10 threads: pid 101: watchdogd"
    [GeneratedRegex(@"Panicked task [^\n]*?pid \d+: ([^\s]+)")]
    private static partial Regex PanickedTask();

    // "... missing sensor(s): mic2 prs0 ..." up to the end of the line or a quote.
    [GeneratedRegex(@"missing sensor\(s\):\s*([^\n""\\]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MissingSensorList();

    [GeneratedRegex(@"\bSEP\b|AppleSEP")]
    private static partial Regex SepWord();
}
