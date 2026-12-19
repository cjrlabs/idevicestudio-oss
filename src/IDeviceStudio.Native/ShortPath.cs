using System.Runtime.InteropServices;
using System.Text;

namespace IDeviceStudio.Native;

/// <summary>
/// The MINGW64 tools (idevicerestore …) take paths in the ANSI code page. Paths with characters outside
/// ASCII (a user folder "Jürgen") are passed as their 8.3 short form, which is ASCII.
/// </summary>
public static partial class ShortPath
{
    /// <summary>The path itself if it is ASCII, otherwise its 8.3 form. The path must exist.</summary>
    /// <exception cref="IOException">No ASCII form (8.3 names disabled on the volume).</exception>
    public static string ForNativeTool(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var full = Path.GetFullPath(path);
        if (Ascii.IsValid(full))
        {
            return full;
        }

        var buffer = new char[1024];
        var length = GetShortPathNameW(full, buffer, (uint)buffer.Length);
        if (length == 0 || length > buffer.Length)
        {
            throw new IOException($"No short path for a non-ASCII path (Win32 error {Marshal.GetLastPInvokeError()}).");
        }

        var shortPath = new string(buffer, 0, (int)length);
        return Ascii.IsValid(shortPath)
            ? shortPath
            : throw new IOException("The path contains non-ASCII characters and the drive has no 8.3 names; choose a folder without special characters.");
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetShortPathNameW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint GetShortPathNameW(string longPath, [Out] char[] shortPath, uint bufferLength);
}
