using DriverPilot.Core.Install;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Providers.Oem;

/// <summary>Download/verify/run helpers shared by the OEM providers' InstallAsync implementations.</summary>
public static class OemInstall
{
    /// <summary>Upper bound for a single vendor installer (BIOS flashers and large graphics drivers can be slow).</summary>
    public static TimeSpan InstallerTimeout { get; set; } = TimeSpan.FromMinutes(45);

    public static TimeSpan ExtractTimeout { get; set; } = TimeSpan.FromMinutes(20);

    public static ProviderInstallResult Fail(string message, int? exitCode = null) => new(false, false, message, exitCode);

    /// <summary>
    /// Downloads <see cref="DriverUpdate.DownloadUrl"/> into the work directory (hash-checked by <see cref="Downloader"/>)
    /// and requires a valid Authenticode signature from a trusted publisher.
    /// Returns the local file, or a failed result explaining why it was rejected.
    /// </summary>
    public static async Task<(string? File, ProviderInstallResult? Error)> DownloadVerifiedAsync(
        DriverUpdate update, InstallContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(update.DownloadUrl))
            return (null, Fail("Güncelleme için indirme adresi yok."));
        if (string.IsNullOrWhiteSpace(update.Sha256) && string.IsNullOrWhiteSpace(update.Md5))
            Log.Warn($"{update.Title}: katalogda hash yok, yalnızca imza doğrulaması yapılacak.");

        context.Progress?.Report($"İndiriliyor: {update.Title}");
        IProgress<DownloadProgress>? progress = context.Progress is null
            ? null
            : new Progress<DownloadProgress>(p => context.Progress.Report(p.Total is > 0
                ? $"İndiriliyor: {Format.Bytes(p.Received)} / {Format.Bytes(p.Total.Value)}"
                : $"İndiriliyor: {Format.Bytes(p.Received)}"));
        string file;
        try
        {
            file = await Downloader.DownloadAsync(update.DownloadUrl, context.WorkDirectory, update.Sha256, update.Md5,
                progress, context.Scan.Http, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or IOException)
        {
            return (null, Fail($"İndirme başarısız: {ex.Message}"));
        }

        context.Progress?.Report("İmza doğrulanıyor...");
        var sig = SignatureVerifier.Verify(file);
        if (!sig.IsValid)
            return (null, Fail($"Dijital imza geçersiz ({sig.Status}): {Path.GetFileName(file)}"));
        if (!SignatureVerifier.IsTrustedPublisher(sig.Signer))
            return (null, Fail($"Güvenilmeyen yayıncı imzası reddedildi: {sig.Signer ?? "bilinmiyor"}"));
        Log.Info($"İmza doğrulandı: {Path.GetFileName(file)} ({sig.Signer})");
        return (file, null);
    }

    /// <summary>Generic installer exit-code mapping (MSI / InstallShield / Inno conventions).</summary>
    public static ProviderInstallResult MapExitCode(
        ProcessResult result, IReadOnlyCollection<int>? extraSuccessCodes = null, bool rebootExpected = false)
    {
        if (result.TimedOut)
            return Fail($"Kurulum {InstallerTimeout.TotalMinutes:0} dakika içinde tamamlanmadı; yükleyici güvenlik için durdurulmadı ve arka planda sürüyor. Bitince yeniden tarayın.", result.ExitCode);
        return result.ExitCode switch
        {
            0 => new ProviderInstallResult(true, rebootExpected,
                rebootExpected ? "Kuruldu, yeniden başlatma gerekiyor." : "Kuruldu.", 0),
            3010 or 1641 => new ProviderInstallResult(true, true, "Kuruldu, yeniden başlatma gerekiyor.", result.ExitCode),
            var c when extraSuccessCodes?.Contains(c) == true => new ProviderInstallResult(true, rebootExpected,
                rebootExpected ? "Kuruldu, yeniden başlatma gerekiyor." : "Kuruldu.", c),
            1602 or 1223 => Fail("Kurulum iptal edildi.", result.ExitCode),
            1618 => Fail("Başka bir kurulum sürüyor; daha sonra tekrar deneyin.", result.ExitCode),
            1603 => Fail("Kurulum sırasında ölümcül hata oluştu (1603).", result.ExitCode),
            _ => Fail($"Kurulum başarısız (çıkış kodu {result.ExitCode}).", result.ExitCode),
        };
    }

    /// <summary>Runs a vendor command string (e.g. <c>"HPUP.exe" silent</c>) through cmd.exe in <paramref name="workingDirectory"/>.</summary>
    public static Task<ProcessResult> RunShellCommandAsync(string command, string workingDirectory, TimeSpan timeout, CancellationToken ct)
    {
        // Catalog command strings go through cmd.exe: refuse anything that could chain or redirect commands.
        if (!IsSafeShellCommand(command))
            throw new InvalidOperationException($"Katalogdaki kurulum komutu güvenli değil, çalıştırılmadı: {command}");
        return ProcessRunner.RunAsync(ProcessRunner.SystemTool("cmd.exe"), $"/d /s /c \"{command}\"", timeout, ct, workingDirectory, killOnTimeout: false);
    }

    internal static bool IsSafeShellCommand(string command) =>
        !string.IsNullOrWhiteSpace(command) && command.IndexOfAny(['&', '|', '<', '>', '^', '\r', '\n', '`']) < 0;

    /// <summary>HP's BIOS utility restarts the PC with -r; DriverPilot never reboots on its own (the user decides).</summary>
    internal static string StripRebootSwitch(string command) =>
        System.Text.RegularExpressions.Regex.Replace(command, @"(?<=\s)[-/]r(?=\s|$)", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Replace("  ", " ").Trim();

    public static string DryRunMessage(DriverUpdate update, string action) =>
        $"Deneme modu: {update.Title} ({update.NewVersion}) için {action}";
}
