using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Devices;
using IDeviceStudio.Core.Diagnostics;

namespace IDeviceStudio.App.ViewModels;

public sealed record LabeledValue(string Label, string Value);

/// <summary>The "at a glance" card above a report's raw text.</summary>
public sealed class CrashAnalysisViewModel
{
    public CrashAnalysisViewModel(CrashAnalysis analysis, IDeviceCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(catalog);

        (Title, Explanation) = Describe(analysis.Hint);
        IsPanic = analysis.Kind == CrashReportKind.KernelPanic;
        IsSevere = analysis.Kind is CrashReportKind.AppCrash or CrashReportKind.KernelPanic;
        Facts = analysis.Facts
            .Select(f => new LabeledValue(Label(f.Kind), f.Kind == CrashFactKind.Model ? ModelName(f.Value, catalog) : f.Value))
            .ToList();
        Sensors = analysis.MissingSensors.Select(s => new LabeledValue(s.Name, Part(s.Part))).ToList();
        FramesText = string.Join(Environment.NewLine, analysis.Frames.Select((f, i) => $"{i,2}  {f}"));
    }

    public string Title { get; }

    public string Explanation { get; }

    /// <summary>Panic hints name likely causes; the card says so.</summary>
    public bool IsPanic { get; }

    /// <summary>Red marker for crashes and panics, orange for limits.</summary>
    public bool IsSevere { get; }

    public IReadOnlyList<LabeledValue> Facts { get; }

    public IReadOnlyList<LabeledValue> Sensors { get; }

    public bool HasSensors => Sensors.Count > 0;

    public string FramesText { get; }

    public bool HasFrames => FramesText.Length > 0;

    private static string ModelName(string identifier, IDeviceCatalog catalog)
        => catalog.Find(identifier) is { } info ? $"{info.Name} ({identifier})" : identifier;

    /// <summary>The short title of a hint (also used by the 30-day overview).</summary>
    internal static string TitleOf(CrashHint hint) => Describe(hint).Title;

    private static (string Title, string Explanation) Describe(CrashHint hint) => hint switch
    {
        CrashHint.AppBadAccess => (Strings.HintAppBadAccessTitle, Strings.HintAppBadAccessText),
        CrashHint.AppAbort => (Strings.HintAppAbortTitle, Strings.HintAppAbortText),
        CrashHint.AppRuntimeError => (Strings.HintAppRuntimeErrorTitle, Strings.HintAppRuntimeErrorText),
        CrashHint.AppWatchdog => (Strings.HintAppWatchdogTitle, Strings.HintAppWatchdogText),
        CrashHint.AppBackgroundLock => (Strings.HintAppBackgroundLockTitle, Strings.HintAppBackgroundLockText),
        CrashHint.AppThermal => (Strings.HintAppThermalTitle, Strings.HintAppThermalText),
        CrashHint.AppResourceLimit => (Strings.HintAppResourceLimitTitle, Strings.HintAppResourceLimitText),
        CrashHint.MemoryAppLimit => (Strings.HintMemoryAppLimitTitle, Strings.HintMemoryAppLimitText),
        CrashHint.MemorySystemPressure => (Strings.HintMemorySystemPressureTitle, Strings.HintMemorySystemPressureText),
        CrashHint.ResourceBackground => (Strings.HintResourceBackgroundTitle, Strings.HintResourceBackgroundText),
        CrashHint.PanicMissingSensors => (Strings.HintPanicMissingSensorsTitle, Strings.HintPanicMissingSensorsText),
        CrashHint.PanicWatchdog => (Strings.HintPanicWatchdogTitle, Strings.HintPanicWatchdogText),
        CrashHint.PanicThermal => (Strings.HintPanicThermalTitle, Strings.HintPanicThermalText),
        CrashHint.PanicStorage => (Strings.HintPanicStorageTitle, Strings.HintPanicStorageText),
        CrashHint.PanicSecureEnclave => (Strings.HintPanicSecureEnclaveTitle, Strings.HintPanicSecureEnclaveText),
        CrashHint.PanicWifi => (Strings.HintPanicWifiTitle, Strings.HintPanicWifiText),
        CrashHint.PanicBaseband => (Strings.HintPanicBasebandTitle, Strings.HintPanicBasebandText),
        CrashHint.PanicGeneric => (Strings.HintPanicGenericTitle, Strings.HintPanicGenericText),
        _ => (Strings.HintAppGenericTitle, Strings.HintAppGenericText),
    };

    private static string Label(CrashFactKind kind) => kind switch
    {
        CrashFactKind.Process => Strings.FactProcess,
        CrashFactKind.BundleId => Strings.FactBundleId,
        CrashFactKind.AppVersion => Strings.FactAppVersion,
        CrashFactKind.OsVersion => Strings.FactOsVersion,
        CrashFactKind.Model => Strings.FactModel,
        CrashFactKind.Exception => Strings.FactException,
        CrashFactKind.Termination => Strings.FactTermination,
        CrashFactKind.KilledProcess => Strings.FactKilledProcess,
        CrashFactKind.KillReason => Strings.FactKillReason,
        CrashFactKind.MemoryUsed => Strings.FactMemoryUsed,
        CrashFactKind.LargestProcess => Strings.FactLargestProcess,
        CrashFactKind.Event => Strings.FactEvent,
        CrashFactKind.Action => Strings.FactAction,
        CrashFactKind.Usage => Strings.FactUsage,
        CrashFactKind.PanicTask => Strings.FactPanicTask,
        CrashFactKind.MissingSensors => Strings.FactMissingSensors,
        CrashFactKind.PanicMessage => Strings.FactPanicMessage,
        _ => kind.ToString(),
    };

    private static string Part(SensorPart part) => part switch
    {
        SensorPart.Microphone => Strings.SensorMicrophone,
        SensorPart.Barometer => Strings.SensorBarometer,
        SensorPart.Battery => Strings.SensorBattery,
        _ => Strings.SensorUnknown,
    };
}
