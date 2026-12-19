using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using IDeviceStudio.App.Resources;
using IDeviceStudio.Core.Diagnostics;
using Microsoft.Extensions.Logging;

namespace IDeviceStudio.App.ViewModels;

/// <summary>The 30-day overview above the crash report list.</summary>
public sealed partial class DiagnosticsPageViewModel
{
    /// <summary>Opening a panic costs a connection each; more than this adds nothing to the verdict.</summary>
    private const int MaxPanicsToAnalyze = 10;

    private static readonly CompositeFormat s_healthCounts = CompositeFormat.Parse(Strings.HealthCountsFormat);
    private static readonly CompositeFormat s_healthNoticeTitle = CompositeFormat.Parse(Strings.HealthNoticeTitleFormat);
    private static readonly CompositeFormat s_healthProblemTitle = CompositeFormat.Parse(Strings.HealthProblemTitleFormat);
    private static readonly CompositeFormat s_healthProblemText = CompositeFormat.Parse(Strings.HealthProblemTextFormat);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHealth), nameof(IsHealthGood), nameof(IsHealthNotice), nameof(IsHealthProblem), nameof(HealthTitle), nameof(HealthText), nameof(HealthCountsText))]
    public partial CrashHealthSummary? Health { get; private set; }

    [ObservableProperty]
    public partial bool IsCheckingHealth { get; private set; }

    public bool HasHealth => Health is not null;

    public bool IsHealthGood => Health?.Level == CrashHealthLevel.Good;

    public bool IsHealthNotice => Health?.Level == CrashHealthLevel.Notice;

    public bool IsHealthProblem => Health?.Level == CrashHealthLevel.Problem;

    public string HealthTitle => Health switch
    {
        null => string.Empty,
        { Level: CrashHealthLevel.Problem, RepeatedPanicCount: var n } => string.Format(CultureInfo.CurrentCulture, s_healthProblemTitle, n),
        { Level: CrashHealthLevel.Notice, KernelPanics: var n } => string.Format(CultureInfo.CurrentCulture, s_healthNoticeTitle, n),
        _ => Strings.HealthGoodTitle,
    };

    public string HealthText => Health switch
    {
        null => string.Empty,
        { Level: CrashHealthLevel.Problem, RepeatedPanic: { } hint } => string.Format(CultureInfo.CurrentCulture, s_healthProblemText, CrashAnalysisViewModel.TitleOf(hint)),
        { Level: CrashHealthLevel.Notice } => Strings.HealthNoticeText,
        _ => Strings.HealthGoodText,
    };

    public string HealthCountsText => Health is { } h
        ? string.Format(CultureInfo.CurrentCulture, s_healthCounts, h.AppCrashes, h.KernelPanics, h.LowMemory, h.ResourceLimits)
        : string.Empty;

    private async Task UpdateHealthAsync(DeviceItemViewModel device, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.Now;
        var reports = _all.Select(r => r.Report).ToList();
        var hints = new Dictionary<string, CrashHint>(StringComparer.Ordinal);
        var panics = CrashHealth.RecentPanics(reports, now).Take(MaxPanicsToAnalyze).ToList();

        if (panics.Count > 1)
        {
            // One panic gives "Notice" whatever its cause; only from two on the cause matters.
            IsCheckingHealth = true;
            try
            {
                foreach (var panic in panics)
                {
                    var content = await _crashes.ReadAsync(device.Udid, panic, cancellationToken).ConfigureAwait(true);
                    if (content.Analysis is { } analysis)
                    {
                        hints[panic.Path] = analysis.Hint;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // Without causes the overview still counts; it just can't say "same cause".
                _logger.LogWarning(ex, "Analysing recent panics failed");
            }
            finally
            {
                IsCheckingHealth = false;
            }
        }

        if (!cancellationToken.IsCancellationRequested && _device == device)
        {
            Health = CrashHealth.Assess(reports, hints, now);
        }
    }

    private void ResetHealth()
    {
        Health = null;
        IsCheckingHealth = false;
    }
}
