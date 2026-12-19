using System.Text;
using IDeviceStudio.Native;

namespace IDeviceStudio.Firmware.Tests;

public sealed class ShortPathTests
{
    [Fact]
    public void Ascii_path_is_kept() => Assert.Equal(Path.GetFullPath(@"C:\Windows"), ShortPath.ForNativeTool(@"C:\Windows"));

    [Fact]
    public void Non_ascii_path_becomes_an_existing_ascii_path()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ids-Jürgen-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(dir);
        try
        {
            string result;
            try
            {
                result = ShortPath.ForNativeTool(dir);
            }
            catch (IOException)
            {
                // 8.3 names disabled on this volume: the error is the expected outcome.
                return;
            }

            Assert.True(Ascii.IsValid(result));
            Assert.True(Directory.Exists(result));
        }
        finally
        {
            Directory.Delete(dir);
        }
    }
}
