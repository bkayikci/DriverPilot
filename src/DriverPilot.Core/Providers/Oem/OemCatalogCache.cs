using System.Net;
using DriverPilot.Core.Install;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Providers.Oem;

/// <summary>
/// Disk cache for OEM catalogs (AppPaths.Cache\Oem\&lt;vendor&gt;). Files younger than the TTL are reused without
/// touching the network; if a refresh fails, a stale copy is still used so scans keep working offline.
/// </summary>
public static class OemCatalogCache
{
    public static TimeSpan DefaultTtl { get; set; } = TimeSpan.FromHours(24);

    public static string VendorDirectory(string vendor)
    {
        var dir = Path.Combine(AppPaths.Cache, "Oem", vendor);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Local path the cache uses for <paramref name="url"/> (file name taken from the URL).</summary>
    public static string PathFor(string url, string vendor) =>
        Path.Combine(VendorDirectory(vendor), Path.GetFileName(new Uri(url).LocalPath));

    public static bool IsFresh(string path, TimeSpan? ttl = null) =>
        File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < (ttl ?? DefaultTtl);

    /// <summary>
    /// Returns a local copy of <paramref name="url"/>, downloading it through <see cref="Downloader"/> (trusted hosts and
    /// optional SHA256 check) when it is missing or older than the TTL.
    /// </summary>
    /// <exception cref="HttpRequestException">The file does not exist on the server (e.g. 404) and no cached copy exists.</exception>
    public static async Task<string> GetAsync(
        string url, string vendor, HttpClient http, CancellationToken ct, string? sha256 = null, TimeSpan? ttl = null)
    {
        var path = PathFor(url, vendor);
        if (IsFresh(path, ttl))
        {
            Log.Debug($"Katalog önbellekten: {path}");
            return path;
        }

        try
        {
            var file = await Downloader.DownloadAsync(url, Path.GetDirectoryName(path)!, sha256, null, null, http, ct)
                .ConfigureAwait(false);
            // Downloader may reuse a hash-verified file without rewriting it; mark it fresh either way.
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            return file;
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            throw; // Callers use 404 to try fallbacks; a stale copy of a removed file is not useful.
        }
        catch (Exception ex) when (ex is not OperationCanceledException && File.Exists(path))
        {
            Log.Warn($"Katalog yenilenemedi ({url}): {ex.Message}. Önbellekteki eski kopya kullanılıyor.");
            return path;
        }
    }

    /// <summary>
    /// Extracts a single-file CAB (OEM catalogs) next to the CAB with expand.exe and returns the extracted file.
    /// Re-extraction is skipped while the CAB has not changed.
    /// </summary>
    public static async Task<string> ExpandCabAsync(string cabPath, CancellationToken ct)
    {
        // Dell and HP sign their catalog CABs. The catalog decides which installers run and with which command
        // line, so an unsigned or tampered catalog is never used (checked on every use, cached or not).
        var sig = SignatureVerifier.Verify(cabPath);
        if (!sig.IsValid || !SignatureVerifier.IsTrustedPublisher(sig.Signer))
        {
            try { File.Delete(cabPath); } catch { /* ignore */ }
            throw new InvalidOperationException($"Katalog imzası doğrulanamadı ({Path.GetFileName(cabPath)}: {sig.Status}, {sig.Signer ?? "imzasız"}); katalog kullanılmadı.");
        }

        var outDir = cabPath + ".x";
        var marker = Path.Combine(outDir, ".extracted");
        if (File.Exists(marker) && File.GetLastWriteTimeUtc(marker) >= File.GetLastWriteTimeUtc(cabPath))
        {
            var cached = LargestFile(outDir);
            if (cached is not null) return cached;
        }

        if (Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true);
        Directory.CreateDirectory(outDir);
        var result = await ProcessRunner.RunAsync(
            ProcessRunner.SystemTool("expand.exe"), $"\"{cabPath}\" -F:* \"{outDir}\"", TimeSpan.FromMinutes(5), ct)
            .ConfigureAwait(false);
        var extracted = LargestFile(outDir);
        if (!result.Success || extracted is null)
            throw new InvalidOperationException(
                $"CAB dosyası açılamadı ({Path.GetFileName(cabPath)}, çıkış kodu {result.ExitCode}): {result.StdOut.Trim()} {result.StdErr.Trim()}".Trim());
        await File.WriteAllTextAsync(marker, DateTime.UtcNow.ToString("O"), ct).ConfigureAwait(false);
        return extracted;
    }

    private static string? LargestFile(string dir) =>
        Directory.Exists(dir)
            ? new DirectoryInfo(dir).GetFiles().Where(f => f.Name != ".extracted")
                .OrderByDescending(f => f.Length).FirstOrDefault()?.FullName
            : null;
}
