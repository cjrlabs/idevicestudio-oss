using IDeviceStudio.Core.Firmware;
using IDeviceStudio.Firmware.Restore;

namespace IDeviceStudio.Firmware.Tests;

public sealed class RestoreOutputTests
{
    [Theory]
    [InlineData("progress: 2 0.540026", 2, 0.540026)]
    [InlineData("progress: 0 0.000000", 0, 0)]
    [InlineData("progress: 7 1.000000", 7, 1)]
    public void Parses_progress(string line, int step, double fraction)
    {
        Assert.True(RestoreOutput.TryParseProgress(line, out var s, out var f));
        Assert.Equal(step, s);
        Assert.Equal(fraction, f, 6);
    }

    [Theory]
    [InlineData("Uploading:   0.4")]
    [InlineData("Sending filesystem now...")]
    [InlineData("progress: x 0.5")]
    public void Ignores_other_lines(string line) => Assert.False(RestoreOutput.TryParseProgress(line, out _, out _));

    [Theory]
    [InlineData(1, RestoreStage.StartingRestore)]
    [InlineData(2, RestoreStage.CopyingSystem)]
    [InlineData(3, RestoreStage.VerifyingSystem)]
    [InlineData(6, RestoreStage.UpdatingFirmware)]
    public void Stage_per_step(int step, RestoreStage stage) => Assert.Equal(stage, RestoreOutput.StageFor(step));

    [Theory]
    [InlineData("ECID: 0x1A2B3C4D5E6F7A", "ECID: <redacted>")]
    [InlineData("UniqueChipID: 7376237402834918", "UniqueChipID: <redacted>")]
    [InlineData("INFO: device serial number is FNMRG0QYG5MY", "INFO: device serial number is <redacted>")]
    [InlineData("Getting ApNonce in Normal mode... 4d df d8 08 03 0c 3c 14 4d c0 38 1f 3d 8a b5 de 91 d1 43 72", "Getting ApNonce in Normal mode... <redacted>")]
    [InlineData("Getting SepNonce in recovery mode... f3 4f dc 7f", "Getting SepNonce in recovery mode... <redacted>")]
    [InlineData("Device 001A2B3C4D5E6F7A has successfully entered restore mode", "Device <redacted> has successfully entered restore mode")]
    [InlineData("SHSH saved to 'cache/shsh/7376237402834918-iPhone7,2-12.5.8.shsh'", "SHSH saved to 'cache/shsh/<redacted>-iPhone7,2-12.5.8.shsh'")]
    [InlineData("CPID:8015 BDID:02 ECID:001A2B3C4D5E6F7A SRNM:[FNMRG0QYG5MY]", "CPID:8015 BDID:02 ECID:<redacted> SRNM:<redacted>")]
    public void Redacts_identifiers(string line, string expected) => Assert.Equal(expected, RestoreOutput.Redact(line));

    [Theory]
    [InlineData("Sending RestoreRamDisk (91715306 bytes)...")]
    [InlineData("iBoot build-version=iBoot-8422.142.2.700.1")]
    [InlineData("Identified device as d20ap, iPhone10,1")]
    [InlineData("ChipID: 32789")]
    public void Keeps_harmless_lines(string line) => Assert.Equal(line, RestoreOutput.Redact(line));

    [Theory]
    [InlineData("Unable to place device into recovery mode from normal mode", true)]
    [InlineData("ERROR: Unable to send TSS request", true)]
    [InlineData("RESTORE FAILED", true)]
    [InlineData("Failed to enter recovery mode", true)]
    [InlineData("Status: Restore Finished", false)]
    public void Detects_error_lines(string line, bool error) => Assert.Equal(error, RestoreOutput.IsErrorLine(line));

    [Fact]
    public void Arguments_target_the_ecid_and_never_prompt()
    {
        var args = IdeviceRestoreRunner.Arguments(new RestoreRequest(0xABC123, "x.ipsw", Erase: true), @"C:\f\x.ipsw", @"C:\c");
        Assert.Equal(["-i", "0xABC123", "-e", "-y", "-P", "-C", @"C:\c", "--logfile=NONE", @"C:\f\x.ipsw"], args);
        Assert.DoesNotContain("-e", IdeviceRestoreRunner.Arguments(new RestoreRequest(1, "x", Erase: false), "x", "c"));
    }
}
