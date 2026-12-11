using System.Security.Cryptography;
using DriverPilot.Core.Providers;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Install;

public sealed record DownloadProgress(long Received, long? Total)
{
    /// <summary>Status line shown while downloading: "İndiriliyor: %45 (12 MB / 84 MB)". The UI reads the "%45" part.</summary>
    public string Describe() => Total is > 0
        ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "İndiriliyor: %{0:0} ({1} / {2})",
            Math.Min(100, Received * 100.0 / Total.Value), Format.Bytes(Received), Format.Bytes(Total.Value))
        : $"İndiriliyor: {Format.Bytes(Received)}";
}

public static class Downloader
{
    /// <summary>Hosts we accept driver payloads from. Anything else is refused.</summary>
    public static readonly string[] TrustedHosts =
    [
        "download.windowsupdate.com", "catalog.s.download.windowsupdate.com", "windowsupdate.com",
        "downloads.dell.com", "dl.dell.com", "dell.com",
        "ftp.hp.com", "ftp.ext.hp.com", "hpia.hpcloud.hp.com", "hp.com",
        "download.lenovo.com", "pcsupport.lenovo.com", "lenovo.com",
        "us.download.nvidia.com", "international.download.nvidia.com", "download.nvidia.com", "nvidia.com",
        "drivers.amd.com", "amd.com",
        "downloadmirror.intel.com", "downloadcenter.intel.com", "intel.com",
        "download.msi.com", "msi.com",
        "dlcdnets.asus.com", "asus.com",
        "download.gigabyte.com", "gigabyte.com",
    ];

    /// <summary>Host check used by providers when filtering catalog URLs (http links are upgraded to https at download time).</summary>
    public static bool IsTrusted(Uri uri) =>
        uri.Scheme is "https" or "http" && IsTrustedHost(uri.Host);

    /// <summary>Strict check applied to the URL actually fetched (after upgrade and redirects).</summary>
    public static bool IsTrustedHttps(Uri uri) => uri.Scheme == "https" && IsTrustedHost(uri.Host);

    private static bool IsTrustedHost(string host) =>
        TrustedHosts.Any(h => host.Equals(h, StringComparison.OrdinalIgnoreCase) ||
                              host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase));

    public static async Task<string> DownloadAsync(
        string url,
        string targetDirectory,
        string? expectedSha256 = null,
        string? expectedMd5 = null,
        IProgress<DownloadProgress>? progress = null,
        HttpClient? http = null,
        CancellationToken ct = default)
    {
        var uri = new Uri(url);
        // Vendor catalogs still list some http:// links; all trusted hosts serve the same files over https.
        if (uri.Scheme == "http") uri = new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri;
        if (!IsTrustedHttps(uri))
            throw new InvalidOperationException($"Güvenilmeyen indirme kaynağı reddedildi: {uri.Host}");

        http ??= Net.SharedHttp;
        Directory.CreateDirectory(targetDirectory);
        var fileName = Path.GetFileName(uri.LocalPath);
        if (string.IsNullOrWhiteSpace(fileName)) fileName = "download.bin";
        var target = Path.Combine(targetDirectory, fileName);

        // Reuse an already verified file.
        if (File.Exists(target) && await HashMatchesAsync(target, expectedSha256, expectedMd5, ct) == true)
        {
            Log.Info($"Önbellekten kullanılıyor: {target}");
            return target;
        }

        var partial = target + ".part";
        Log.Info($"İndiriliyor: {url}");
        using (var resp = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            // Redirects are followed automatically: re-check where we actually ended up.
            if (resp.RequestMessage?.RequestUri is { } final && !IsTrustedHttps(final))
                throw new InvalidOperationException($"İndirme güvenilmeyen bir adrese yönlendirildi: {final.Host}");
            var total = resp.Content.Headers.ContentLength;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(partial);
            var buffer = new byte[1 << 16];
            long received = 0;
            int read;
            var lastReport = DateTime.MinValue;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;
                if (progress is not null && (DateTime.UtcNow - lastReport).TotalMilliseconds > 250)
                {
                    progress.Report(new DownloadProgress(received, total));
                    lastReport = DateTime.UtcNow;
                }
            }
            progress?.Report(new DownloadProgress(received, total));
        }

        File.Move(partial, target, overwrite: true);

        var ok = await HashMatchesAsync(target, expectedSha256, expectedMd5, ct);
        if (ok == false)
        {
            File.Delete(target);
            throw new InvalidOperationException($"Dosya bütünlük kontrolü başarısız (hash uyuşmuyor): {fileName}");
        }
        return target;
    }

    /// <summary>Returns null when no hash was supplied, otherwise whether it matched.</summary>
    public static async Task<bool?> HashMatchesAsync(string file, string? sha256, string? md5, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(sha256))
            return string.Equals(await HashAsync(file, SHA256.Create(), ct), sha256.Trim(), StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(md5))
            return string.Equals(await HashAsync(file, MD5.Create(), ct), md5.Trim(), StringComparison.OrdinalIgnoreCase);
        return null;
    }

    public static async Task<string> HashAsync(string file, HashAlgorithm algo, CancellationToken ct)
    {
        using (algo)
        {
            await using var fs = File.OpenRead(file);
            var hash = await algo.ComputeHashAsync(fs, ct);
            return Convert.ToHexString(hash);
        }
    }
}
