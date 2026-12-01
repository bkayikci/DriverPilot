using System.Runtime.InteropServices;

namespace DriverPilot.Core.Inventory;

/// <summary>Driver bound to a device, read live from the PnP manager.</summary>
public sealed record LiveDriver(string? Inf, string? Version, string? Provider, DateTime? Date);

/// <summary>
/// Reads a device's current driver straight from the Configuration Manager (the same source Device Manager uses).
/// WMI's Win32_PnPSignedDriver is served from a cache that can lag minutes behind a driver change, so verification
/// after an install or rollback must not rely on it.
/// </summary>
public static class LiveDriverInfo
{
    private static readonly Guid DriverKeys = new("a8b865dd-2e3d-4094-ad97-e593a70c75d6");
    private const uint PidDriverDate = 2, PidDriverVersion = 3, PidDriverInfPath = 5, PidDriverProvider = 9;
    private const uint DevpropTypeString = 0x12, DevpropTypeFiletime = 0x10;
    private const int CrSuccess = 0, CrBufferSmall = 0x1A;

    /// <summary>Null when the device is not present or has no driver.</summary>
    public static LiveDriver? Get(string instanceId)
    {
        try
        {
            if (CM_Locate_DevNodeW(out var node, instanceId, 0) != CrSuccess) return null;
            var inf = ReadString(node, PidDriverInfPath);
            var version = ReadString(node, PidDriverVersion);
            if (inf is null && version is null) return null;
            return new LiveDriver(inf, version, ReadString(node, PidDriverProvider), ReadDate(node, PidDriverDate));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static byte[]? Read(uint node, uint pid, uint expectedType)
    {
        var key = new DevPropKey { fmtid = DriverKeys, pid = pid };
        uint size = 0;
        var cr = CM_Get_DevNode_PropertyW(node, ref key, out var type, null, ref size, 0);
        if (cr != CrBufferSmall || size == 0) return null;
        var buffer = new byte[size];
        cr = CM_Get_DevNode_PropertyW(node, ref key, out type, buffer, ref size, 0);
        return cr == CrSuccess && type == expectedType ? buffer : null;
    }

    private static string? ReadString(uint node, uint pid)
    {
        var b = Read(node, pid, DevpropTypeString);
        if (b is null) return null;
        var s = System.Text.Encoding.Unicode.GetString(b).TrimEnd('\0');
        return s.Length == 0 ? null : s;
    }

    private static DateTime? ReadDate(uint node, uint pid)
    {
        var b = Read(node, pid, DevpropTypeFiletime);
        return b is { Length: >= 8 } ? DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 0)).Date : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevPropKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DevPropKey key, out uint propertyType,
        byte[]? buffer, ref uint bufferSize, uint flags);
}
