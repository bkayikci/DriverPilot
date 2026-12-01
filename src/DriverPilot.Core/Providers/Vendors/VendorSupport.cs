using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DriverPilot.Core.Install;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Providers.Vendors;

/// <summary>
/// HTTP helper for vendor metadata lookups: per-request timeout, on-disk cache in <see cref="AppPaths.Cache"/>
/// and "never throw on network errors" semantics (callers get null and a warning is logged).
/// Cancellation requested by the caller is still propagated as <see cref="OperationCanceledException"/>.
/// </summary>
internal static class VendorHttp
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromHours(12);
    /// <summary>Stale cache entries younger than this are used when the vendor site is unreachable.</summary>
    public static readonly TimeSpan StaleFallback = TimeSpan.FromDays(7);
    public static TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(45);

    public static string CacheDirectory => Path.Combine(AppPaths.Cache, "vendors");

    public static async Task<string?> GetStringAsync(
        HttpClient http, string url, string cacheKey, CancellationToken ct,
        Func<string, bool>? validate = null, TimeSpan? ttl = null)
    {
        var bytes = await GetBytesAsync(http, url, cacheKey, ct,
            validate is null ? null : b => validate(Encoding.UTF8.GetString(b)), ttl);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    public static async Task<byte[]?> GetBytesAsync(
        HttpClient http, string url, string cacheKey, CancellationToken ct,
        Func<byte[], bool>? validate = null, TimeSpan? ttl = null)
    {
        var cacheFile = Path.Combine(CacheDirectory, SafeFileName(cacheKey));
        var fresh = TryReadCache(cacheFile, ttl ?? DefaultTtl);
        if (fresh is not null)
        {
            Log.Debug($"Önbellekten okundu: {cacheKey}");
            return fresh;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(RequestTimeout);
            HttpResponseMessage resp;
            try
            {
                resp = await http.GetAsync(url, HttpCompletionOption.ResponseContentRead, timeout.Token);
            }
            catch (HttpRequestException ex) when (ex.StatusCode is null)
            {
                // Transient connection/DNS failures are common right after resume or on flaky Wi-Fi: retry once.
                Log.Debug($"Bağlantı hatası, yeniden deneniyor ({ex.Message}): {Shorten(url)}");
                await Task.Delay(TimeSpan.FromSeconds(2), timeout.Token);
                resp = await http.GetAsync(url, HttpCompletionOption.ResponseContentRead, timeout.Token);
            }
            using var _ = resp;
            if (!resp.IsSuccessStatusCode)
            {
                Log.Warn($"Üretici sunucusu {(int)resp.StatusCode} ({resp.StatusCode}) döndürdü: {Shorten(url)}");
                return Stale(cacheFile, cacheKey);
            }
            var data = await resp.Content.ReadAsByteArrayAsync(timeout.Token);
            if (validate is not null && !validate(data))
            {
                Log.Warn($"Üretici yanıtı beklenen biçimde değil: {Shorten(url)}");
                return Stale(cacheFile, cacheKey);
            }
            WriteCache(cacheFile, data);
            return data;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidOperationException)
        {
            var reason = ex is OperationCanceledException ? "zaman aşımı" : ex.Message;
            Log.Warn($"Üretici sunucusuna ulaşılamadı ({reason}): {Shorten(url)}");
            return Stale(cacheFile, cacheKey);
        }
    }

    private static byte[]? Stale(string cacheFile, string cacheKey)
    {
        var stale = TryReadCache(cacheFile, StaleFallback);
        if (stale is not null) Log.Warn($"Eski önbellek kaydı kullanılıyor: {cacheKey}");
        return stale;
    }

    private static byte[]? TryReadCache(string file, TimeSpan maxAge)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists || info.Length == 0) return null;
            if (DateTime.UtcNow - info.LastWriteTimeUtc > maxAge) return null;
            return File.ReadAllBytes(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteCache(string file, byte[] data)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Debug($"Önbelleğe yazılamadı ({file}): {ex.Message}");
        }
    }

    internal static string SafeFileName(string key)
    {
        var sb = new StringBuilder(key.Length);
        foreach (var c in key)
            sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_');
        var name = sb.ToString();
        if (name.Length > 120)
            name = name[..80] + "_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        return name + ".cache";
    }

    private static string Shorten(string url) => url.Length > 160 ? url[..160] + "…" : url;
}

/// <summary>Shared install flow for vendor providers (dry-run, manual links and silent executables).</summary>
internal static class VendorInstaller
{
    public static ProviderInstallResult DryRun(DriverUpdate update) => update.InstallKind switch
    {
        InstallKind.ManualLink => new(true, false,
            $"Deneme modu: otomatik kurulum yok; kullanıcıya şu sayfa önerilecekti: {update.InfoUrl ?? update.DownloadUrl}"),
        InstallKind.Executable => new(true, false,
            $"Deneme modu: {update.DownloadUrl} indirilip imzası doğrulanacak ve '{update.SilentArguments}' parametreleriyle sessiz kurulacaktı."),
        _ => new(true, false, $"Deneme modu: {update.Title} kurulacaktı."),
    };

    public static ProviderInstallResult ManualLink(DriverUpdate update)
    {
        var url = update.InfoUrl ?? update.DownloadUrl;
        return new ProviderInstallResult(false, false,
            url is null
                ? $"{update.Title} otomatik kurulamaz; lütfen üreticinin destek sayfasını ziyaret edin."
                : $"{update.Title} otomatik kurulamaz; lütfen şu sayfayı ziyaret edip üreticinin yönergelerini izleyin: {url}");
    }

    /// <summary>
    /// Downloads a vendor installer from a trusted host, verifies hash + Authenticode signature + publisher
    /// and runs it with the update's silent arguments.
    /// </summary>
    public static async Task<ProviderInstallResult> RunExecutableAsync(
        DriverUpdate update,
        InstallContext context,
        Func<ProcessResult, ProviderInstallResult> mapResult,
        TimeSpan timeout,
        CancellationToken ct,
        string? expectedSha1 = null)
    {
        if (string.IsNullOrWhiteSpace(update.DownloadUrl))
            return new ProviderInstallResult(false, false, "İndirme adresi bulunamadı.");
        if (!Uri.TryCreate(update.DownloadUrl, UriKind.Absolute, out var uri) || !Downloader.IsTrusted(uri))
            return new ProviderInstallResult(false, false, $"Güvenilmeyen indirme kaynağı: {update.DownloadUrl}");

        Elevation.Require($"{update.Source} sürücü kurulumu");

        context.Progress?.Report($"İndiriliyor: {update.Title}");
        var progress = context.Progress is null ? null : new Progress<DownloadProgress>(p =>
            context.Progress.Report(p.Total is > 0
                ? string.Format(CultureInfo.InvariantCulture, "İndiriliyor: %{0:0} ({1} / {2})",
                    p.Received * 100.0 / p.Total.Value, Format.Bytes(p.Received), Format.Bytes(p.Total.Value))
                : $"İndiriliyor: {Format.Bytes(p.Received)}"));

        string file;
        try
        {
            file = await Downloader.DownloadAsync(update.DownloadUrl, context.WorkDirectory,
                update.Sha256, update.Md5, progress, context.Scan.Http, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or OperationCanceledException)
        {
            return new ProviderInstallResult(false, false, $"İndirme başarısız: {ex.Message}");
        }

        if (!string.IsNullOrWhiteSpace(expectedSha1))
        {
            var actual = await Downloader.HashAsync(file, SHA1.Create(), ct);
            if (!string.Equals(actual, expectedSha1.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(file);
                return new ProviderInstallResult(false, false, "Dosya bütünlük kontrolü başarısız (SHA-1 uyuşmuyor).");
            }
        }

        context.Progress?.Report("İmza doğrulanıyor...");
        var sig = SignatureVerifier.Verify(file);
        if (!sig.IsValid || !SignatureVerifier.IsTrustedPublisher(sig.Signer))
            return new ProviderInstallResult(false, false,
                $"İmza doğrulaması başarısız ({sig.Status}, imzalayan: {sig.Signer ?? "yok"}); kurulum yapılmadı.");

        context.Progress?.Report($"Kuruluyor: {update.Title}");
        Log.Info($"{update.Source}: {Path.GetFileName(file)} {update.SilentArguments} çalıştırılıyor (imzalayan: {sig.Signer}).");
        var result = await ProcessRunner.RunAsync(file, update.SilentArguments ?? "", timeout, ct, context.WorkDirectory, killOnTimeout: false);
        if (result.TimedOut)
            return new ProviderInstallResult(false, false, $"Kurulum {timeout.TotalMinutes:0} dakika içinde tamamlanmadı; yükleyici güvenlik için durdurulmadı ve arka planda sürüyor. Bitince yeniden tarayın.", result.ExitCode);
        return mapResult(result);
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch { /* best effort */ }
    }
}

/// <summary>Small parsing helpers shared by vendor providers.</summary>
internal static class VendorText
{
    /// <summary>Parses sizes such as "1.04 GB", "990.86 MB", "79 MB".</summary>
    public static long? ParseSize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Regex.Match(text, @"([\d.,]+)\s*(KB|MB|GB|B)\b",
            RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        if (!double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            return null;
        var mult = m.Groups[2].Value.ToUpperInvariant() switch
        {
            "GB" => 1024d * 1024 * 1024,
            "MB" => 1024d * 1024,
            "KB" => 1024d,
            _ => 1d,
        };
        return (long)(v * mult);
    }

    /// <summary>Strips tags/scripts from HTML and joins text nodes with " | " for simple label/value scraping.</summary>
    public static string HtmlToText(string html)
    {
        var s = Regex.Replace(html, @"<(script|style)\b[^>]*>.*?</\1>", " ",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);
        s = Regex.Replace(s, "<[^>]*>", " | ");
        s = WebUtility.HtmlDecode(s).Replace("​", "");
        s = Regex.Replace(s, @"(\s*\|\s*)+", " | ");
        return Regex.Replace(s, @"[ \t\r\n]+", " ");
    }
}
