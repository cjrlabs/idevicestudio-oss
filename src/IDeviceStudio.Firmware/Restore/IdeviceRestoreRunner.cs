using System.Diagnostics;
using System.Globalization;
using IDeviceStudio.Core.Firmware;
using IDeviceStudio.Native;

namespace IDeviceStudio.Firmware.Restore;

/// <summary>
/// idevicerestore as a separate process (LGPL tool, never linked). Progress comes from stderr in real time;
/// stdout text is buffered by the MINGW runtime and arrives in bursts, so it only feeds the details log.
/// </summary>
public sealed class IdeviceRestoreRunner : IRestoreRunner
{
    private readonly string _executable;
    private readonly string _cacheDirectory;

    /// <param name="executable">Path of idevicerestore.exe (shipped next to the app).</param>
    /// <param name="cacheDirectory">Extracted files and SHSH blobs (-C).</param>
    public IdeviceRestoreRunner(string executable, string cacheDirectory)
    {
        _executable = executable;
        _cacheDirectory = cacheDirectory;
    }

    public async Task<RestoreResult> RunAsync(RestoreRequest request, IProgress<RestoreProgress>? progress, Action<string>? output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Directory.CreateDirectory(_cacheDirectory);
        var start = new ProcessStartInfo(_executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            WorkingDirectory = ShortPath.ForNativeTool(_cacheDirectory),
        };
        foreach (var argument in Arguments(request, ShortPath.ForNativeTool(request.IpswPath), ShortPath.ForNativeTool(_cacheDirectory)))
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var gate = new Lock();
        string? lastError = null;

        void OnLine(string? raw)
        {
            if (raw is null)
            {
                return;
            }

            lock (gate)
            {
                if (RestoreOutput.TryParseProgress(raw, out var step, out var fraction))
                {
                    progress?.Report(new RestoreProgress(RestoreOutput.StageFor(step), Math.Clamp(fraction, 0, 1)));
                    return;
                }

                var line = RestoreOutput.Redact(raw.TrimEnd());
                if (line.Length == 0 || line.StartsWith("Uploading:", StringComparison.Ordinal))
                {
                    return;
                }

                if (RestoreOutput.IsErrorLine(line))
                {
                    lastError = line;
                }

                output?.Invoke(line);
            }
        }

        process.OutputDataReceived += (_, e) => OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        progress?.Report(new RestoreProgress(RestoreStage.StartingRestore, 0));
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

        // Flush the async readers.
        process.WaitForExit();
        lock (gate)
        {
            var succeeded = process.ExitCode == 0;
            if (succeeded)
            {
                progress?.Report(new RestoreProgress(RestoreStage.UpdatingFirmware, 1));
            }

            return new RestoreResult(succeeded, process.ExitCode, succeeded ? null : lastError);
        }
    }

    internal static IReadOnlyList<string> Arguments(RestoreRequest request, string ipsw, string cache)
    {
        List<string> args = ["-i", "0x" + request.Ecid.ToString("X", CultureInfo.InvariantCulture)];
        if (request.Erase)
        {
            args.Add("-e");
        }

        // -y: our own confirmation and Find My check came before. -P: plain "progress: step fraction".
        args.AddRange(["-y", "-P", "-C", cache, "--logfile=NONE", ipsw]);
        return args;
    }
}
