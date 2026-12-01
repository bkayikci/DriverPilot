using System.Runtime.InteropServices;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Cleanup;

public sealed class RecycleBinTarget : ICleanupTarget
{
    public string Id => "recyclebin";
    public string Name => "Geri Dönüşüm Kutusu";
    public string Description => "Tüm sürücülerdeki Geri Dönüşüm Kutusu içeriği kalıcı olarak silinir.";
    public CleanupRisk Risk => CleanupRisk.Moderate;
    public bool RequiresAdmin => false;
    public bool DefaultSelected => false;

    public Task<CleanupAnalysis> AnalyzeAsync(CancellationToken ct)
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        var hr = SHQueryRecycleBin(null, ref info);
        return Task.FromResult(hr == 0
            ? new CleanupAnalysis(Id, info.i64Size, (int)Math.Min(info.i64NumItems, int.MaxValue))
            : new CleanupAnalysis(Id, 0, 0, "Geri Dönüşüm Kutusu okunamadı"));
    }

    public async Task<CleanupResult> CleanAsync(bool dryRun, CancellationToken ct)
    {
        var a = await AnalyzeAsync(ct);
        if (dryRun || a.Items == 0) return new CleanupResult(Id, a.Bytes, a.Items, 0, dryRun);
        const uint flags = 0x1 | 0x2 | 0x4; // no confirmation, no progress UI, no sound
        var hr = SHEmptyRecycleBin(IntPtr.Zero, null, flags);
        return hr == 0
            ? new CleanupResult(Id, a.Bytes, a.Items, 0, false)
            : new CleanupResult(Id, 0, 0, a.Items, false, $"Boşaltılamadı (0x{hr:X8})");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);
}

/// <summary>Windows component store cleanup (WinSxS) via DISM. Slow, admin-only, no size estimate.</summary>
public sealed class ComponentStoreTarget : ICleanupTarget
{
    public string Id => "winsxs";
    public string Name => "Windows bileşen deposu (WinSxS)";
    public string Description => "DISM ile eski Windows güncelleme bileşenlerini temizler. 5-15 dakika sürebilir.";
    public CleanupRisk Risk => CleanupRisk.Advanced;
    public bool RequiresAdmin => true;
    public bool DefaultSelected => false;

    public Task<CleanupAnalysis> AnalyzeAsync(CancellationToken ct) =>
        Task.FromResult(new CleanupAnalysis(Id, 0, 0, "Boyut önceden hesaplanmaz"));

    public async Task<CleanupResult> CleanAsync(bool dryRun, CancellationToken ct)
    {
        if (dryRun) return new CleanupResult(Id, 0, 0, 0, true, "Deneme modu: DISM /StartComponentCleanup çalıştırılacaktı.");
        if (!Elevation.IsAdministrator) return new CleanupResult(Id, 0, 0, 0, false, "Yönetici yetkisi gerekiyor.");
        var before = FreeSpace();
        var r = await ProcessRunner.RunAsync(ProcessRunner.SystemTool("dism.exe"),
            "/Online /Cleanup-Image /StartComponentCleanup /Quiet", TimeSpan.FromMinutes(60), ct);
        var freed = Math.Max(0, FreeSpace() - before);
        return new CleanupResult(Id, freed, r.ExitCode == 0 ? 1 : 0, 0, false,
            r.ExitCode == 0 ? null : $"DISM çıkış kodu {r.ExitCode}");
    }

    private static long FreeSpace() =>
        new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!).AvailableFreeSpace;
}
