using System.Collections.Frozen;
using System.Runtime.InteropServices;
using IDeviceStudio.Native.Interop;

namespace IDeviceStudio.Native;

/// <summary>Boot stage of a device seen by libirecovery.</summary>
public enum RecoveryMode
{
    /// <summary>iBoot recovery ("Connect to computer" screen). USB product IDs 0x1280–0x1283.</summary>
    Recovery,

    /// <summary>Bootrom DFU (incl. WTF and port DFU), black screen.</summary>
    Dfu,

    /// <summary>DFU exposed through Apple's debug USB interface (KIS, product ID 0x1881), seen on A16.</summary>
    DfuKis,
}

/// <summary>
/// What libirecovery reports for a device in Recovery or DFU. ECID identifies the device
/// permanently (like a UDID): never log it unredacted. Serial number and IMEI are not copied.
/// </summary>
public sealed record RecoveryDeviceInfo(
    ulong Ecid,
    RecoveryMode Mode,
    uint ChipId,
    uint BoardId,
    string? ProductType,
    string? HardwareModel,
    string? BootromVersion);

/// <summary>Lookups in libirecovery's built-in device table (chip + board → product type).</summary>
public static unsafe class RecoveryDeviceTable
{
    private static readonly Lazy<FrozenDictionary<(uint Chip, uint Board), (string ProductType, string HardwareModel)>> s_table = new(Load);

    public static (string ProductType, string HardwareModel)? Find(uint chipId, uint boardId)
        => s_table.Value.TryGetValue((chipId, boardId), out var entry) ? entry : null;

    private static FrozenDictionary<(uint Chip, uint Board), (string ProductType, string HardwareModel)> Load()
    {
        var result = new Dictionary<(uint, uint), (string, string)>();
        for (var device = LibIRecovery.irecv_devices_get_all(); device != null && device->ProductType != 0; device++)
        {
            var productType = Marshal.PtrToStringUTF8(device->ProductType);
            var hardwareModel = Marshal.PtrToStringUTF8(device->HardwareModel);
            if (productType is not null && hardwareModel is not null)
            {
                // Some boards appear twice (e.g. two chip variants); the first entry wins.
                result.TryAdd((device->ChipId, device->BoardId), (productType, hardwareModel));
            }
        }

        return result.ToFrozenDictionary();
    }
}

internal static unsafe class RecoveryInfoReader
{
    private const ushort KisProductId = 0x1881;

    internal static RecoveryMode ToMode(int mode, ushort productId) => productId switch
    {
        KisProductId => RecoveryMode.DfuKis,
        >= 0x1280 and <= 0x1283 => RecoveryMode.Recovery,
        _ => mode is >= 0x1280 and <= 0x1283 ? RecoveryMode.Recovery : RecoveryMode.Dfu,
    };

    internal static RecoveryDeviceInfo Read(LibIRecovery.IRecvDeviceInfo* info, int mode)
    {
        var known = RecoveryDeviceTable.Find(info->Cpid, info->Bdid);
        return new RecoveryDeviceInfo(
            info->Ecid,
            ToMode(mode, info->Pid),
            info->Cpid,
            info->Bdid,
            known?.ProductType,
            known?.HardwareModel,
            info->Srtg == 0 ? null : Marshal.PtrToStringUTF8(info->Srtg));
    }
}
