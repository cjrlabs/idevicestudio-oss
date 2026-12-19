using System.ComponentModel;
using System.Diagnostics;

namespace IDeviceStudio.Devices.Drivers;

public enum InstallOutcome
{
    Installed,
    InstalledRebootRequired,
    AnotherInstallRunning,
    Cancelled,
    Failed,
}

public sealed record InstallResult(InstallOutcome Outcome, int ExitCode, string LogPath);

/// <summary>Download, verify and install Apple Mobile Device Support.</summary>
public static class AppleDriverInstaller
{
    /// <summary>Downloads the MSI and checks size + Authenticode signer before it may be installed.</summary>
    /// <exception cref="InvalidDataException">Size or signature does not match. The file is deleted.</exception>
    public static async Task<(string Path, SignatureCheck Signature)> DownloadAndVerifyAsync(
        HttpClient http, AmdsPackage package, string directory, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(package);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"AppleMobileDeviceSupport64-{package.ProductId}.msi");

        using (var response = await http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            response.EnsureSuccessStatusCode();
            var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await using (source.ConfigureAwait(false))
            await using (target.ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > package.Size)
                    {
                        break;
                    }

                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    progress?.Report((double)total / package.Size);
                }
            }
        }

        var length = new FileInfo(path).Length;
        if (length != package.Size)
        {
            File.Delete(path);
            throw new InvalidDataException($"Size mismatch: expected {package.Size}, got {length}.");
        }

        var signature = AuthenticodeVerifier.Verify(path);
        if (!signature.IsSignedByApple)
        {
            File.Delete(path);
            throw new InvalidDataException($"Signature check failed (0x{signature.Result:X8}, signer: {signature.Signer ?? "none"}).");
        }

        return (path, signature);
    }

    /// <summary>
    /// Runs msiexec elevated (UAC prompt). Spike shortcut: the app will do this through its
    /// separate elevated helper instead.
    /// </summary>
    public static async Task<InstallResult> InstallAsync(string msiPath, string logPath, CancellationToken cancellationToken = default)
    {
        // Re-check right before installing: the file may have changed since download.
        if (!AuthenticodeVerifier.Verify(msiPath).IsSignedByApple)
        {
            throw new InvalidDataException("Signature check failed before install.");
        }

        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
            Arguments = $"/i \"{msiPath}\" /qn /norestart /l*v \"{logPath}\"",
            UseShellExecute = true,
            Verb = "runas",
        };

        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: UAC declined
        {
            return new InstallResult(InstallOutcome.Cancelled, 1602, logPath);
        }

        if (process is null)
        {
            return new InstallResult(InstallOutcome.Failed, -1, logPath);
        }

        using (process)
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var code = process.ExitCode;
            return new InstallResult(OutcomeOf(code), code, logPath);
        }
    }

    /// <summary>What an msiexec exit code means for the user.</summary>
    public static InstallOutcome OutcomeOf(int msiExitCode) => msiExitCode switch
    {
        0 => InstallOutcome.Installed,
        3010 or 1641 => InstallOutcome.InstalledRebootRequired,
        1618 => InstallOutcome.AnotherInstallRunning,
        1602 => InstallOutcome.Cancelled,
        _ => InstallOutcome.Failed,
    };
}
