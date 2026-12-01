using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Bios;

public enum BiosCheckLevel { Ok, Warning, Error }

public sealed record BiosCheck(BiosCheckLevel Level, string Title, string Detail);

/// <summary>Result of inspecting an MSI BIOS zip (e.g. 7B89v2P3.zip) against this PC.</summary>
public sealed class BiosPackageInfo
{
    public required string ZipPath { get; init; }
    /// <summary>Board code from the image name, e.g. "7B89".</summary>
    public string? BoardId { get; init; }
    /// <summary>The flashable image inside the zip, e.g. "E7B89AMS.2P3".</summary>
    public string? ImageEntry { get; init; }
    public long ImageSize { get; init; }
    /// <summary>MSI version, e.g. "2.P3".</summary>
    public string? Version { get; init; }
    public string? InstalledVersion { get; init; }
    public string? ReleaseNotes { get; init; }
    public string? DownloadUrl { get; init; }
    public string? ZipSha256 { get; init; }
    public List<BiosCheck> Checks { get; } = [];

    /// <summary>Preparing a USB stick is allowed only when no check failed.</summary>
    public bool CanPrepare => ImageEntry is not null && Checks.All(c => c.Level != BiosCheckLevel.Error);
}

public sealed record UsbDrive(string Root, string Label, string FileSystem, long FreeBytes, long TotalBytes)
{
    public bool IsFat32 => FileSystem.Equals("FAT32", StringComparison.OrdinalIgnoreCase);
    public string Display => $"{Root.TrimEnd('\\')} {(string.IsNullOrWhiteSpace(Label) ? "USB bellek" : Label)} · {FileSystem} · {Format.Bytes(FreeBytes)} boş";
}

public sealed record BiosPrepareResult(bool Success, string Message, string? TargetFile = null);

/// <summary>
/// MSI desktop boards are flashed from the firmware's own M-Flash tool, not from Windows. DriverPilot therefore
/// automates everything around it: verify the downloaded package (official source, right board, newer version, a
/// single image), copy the image to a FAT32 USB stick with hash verification, and show the M-Flash steps.
/// Nothing is ever flashed and no drive is ever formatted.
/// </summary>
public static class MsiBiosPackage
{
    private static readonly Regex ImageName = new(@"^E(?<board>[0-9A-Z]{4})AMS\.(?<ver>[0-9A-Z]{3})$", RegexOptions.IgnoreCase);
    private static readonly Regex BoardInText = new(@"MS-(?<board>[0-9A-Z]{4})\b", RegexOptions.IgnoreCase);
    private const long MinImage = 4L << 20, MaxImage = 64L << 20;

    /// <summary>"B450M MORTAR MAX (MS-7B89)" → "7B89".</summary>
    public static string? BoardIdFrom(SystemInfo system)
    {
        foreach (var text in new[] { system.BaseBoardProduct, system.Model, system.ProductName })
        {
            if (text is not null && BoardInText.Match(text) is { Success: true } m) return m.Groups["board"].Value.ToUpperInvariant();
        }
        return null;
    }

    /// <summary>"2P3" → "2.P3".</summary>
    public static string FormatVersion(string raw) => raw.Length == 3 ? $"{raw[0]}.{raw[1..]}".ToUpperInvariant() : raw.ToUpperInvariant();

    /// <summary>
    /// Compares MSI BIOS versions ("2.H0" vs "2.P3"). MSI counts 0-9 then A-Z per position, which is ordinal order.
    /// Null when the formats differ and cannot be compared.
    /// </summary>
    public static int? CompareVersions(string? a, string? b)
    {
        if (a is null || b is null) return null;
        var x = a.Replace(".", "").Trim().ToUpperInvariant();
        var y = b.Replace(".", "").Trim().ToUpperInvariant();
        if (x.Length != y.Length || x.Length == 0 || !x.All(char.IsLetterOrDigit) || !y.All(char.IsLetterOrDigit)) return null;
        return Math.Sign(string.CompareOrdinal(x, y));
    }

    /// <summary>The URL Windows recorded when the file was downloaded (Mark of the Web), if any.</summary>
    public static string? ReadDownloadUrl(string path)
    {
        try
        {
            var zone = File.ReadAllText(path + ":Zone.Identifier");
            var line = zone.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("HostUrl=", StringComparison.OrdinalIgnoreCase));
            return line?["HostUrl=".Length..].Trim();
        }
        catch (Exception) { return null; }
    }

    public static bool IsOfficialMsiUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" &&
        (u.Host.Equals("msi.com", StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith(".msi.com", StringComparison.OrdinalIgnoreCase));

    public static BiosPackageInfo Inspect(string zipPath, SystemInfo system) =>
        Inspect(zipPath, system, ReadDownloadUrl(zipPath));

    public static BiosPackageInfo Inspect(string zipPath, SystemInfo system, string? downloadUrl)
    {
        BiosPackageInfo Failed(string title, string detail, string? sha = null, string? notes = null)
        {
            var info = new BiosPackageInfo
            {
                ZipPath = zipPath, DownloadUrl = downloadUrl, InstalledVersion = system.BiosVersion, ZipSha256 = sha, ReleaseNotes = notes,
            };
            info.Checks.Add(new BiosCheck(BiosCheckLevel.Error, title, detail));
            return info;
        }
        if (!File.Exists(zipPath)) return Failed("Dosya bulunamadı", zipPath);

        string? sha;
        using (var fs = File.OpenRead(zipPath)) sha = Convert.ToHexString(SHA256.HashData(fs));

        ZipArchive zip;
        try { zip = ZipFile.OpenRead(zipPath); }
        catch (InvalidDataException) { return Failed("Zip açılamadı", "Dosya bozuk ya da zip değil. MSI'nin sitesinden yeniden indirin.", sha); }

        using (zip)
        {
            var images = zip.Entries.Where(e => ImageName.IsMatch(e.Name)).ToList();
            var notesEntry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && e.Length < 64 * 1024);
            string? notes = null;
            if (notesEntry is not null)
            {
                using var r = new StreamReader(notesEntry.Open());
                notes = TrimNotes(r.ReadToEnd());
            }

            if (images.Count != 1)
                return Failed(images.Count == 0 ? "BIOS dosyası bulunamadı" : "Birden fazla BIOS dosyası var",
                    images.Count == 0 ? "Zip'te MSI BIOS görüntüsü (E????AMS.???) yok." : "Hangisinin kurulacağı belirsiz; MSI'nin sitesinden yalnızca kartınızın BIOS'unu indirin.",
                    sha, notes);

            var image = images[0];
            var m = ImageName.Match(image.Name);
            var board = m.Groups["board"].Value.ToUpperInvariant();
            var version = FormatVersion(m.Groups["ver"].Value);
            var info = new BiosPackageInfo
            {
                ZipPath = zipPath, BoardId = board, ImageEntry = image.Name, ImageSize = image.Length, Version = version,
                InstalledVersion = system.BiosVersion, ReleaseNotes = notes, DownloadUrl = downloadUrl, ZipSha256 = sha,
            };

            // 1) Right board: a BIOS for another model can brick the PC.
            var mine = BoardIdFrom(system);
            if (mine is null)
                info.Checks.Add(new(BiosCheckLevel.Error, "Anakart modeli belirlenemedi",
                    "Bu bilgisayarın MSI kart kodu (MS-xxxx) okunamadı; yanlış BIOS kartı bozabileceği için hazırlama yapılmaz."));
            else if (!mine.Equals(board, StringComparison.OrdinalIgnoreCase))
                info.Checks.Add(new(BiosCheckLevel.Error, "Bu BIOS başka bir anakart için",
                    $"Dosya MS-{board} içindir, bu bilgisayarın kartı MS-{mine}. Yanlış BIOS kartı açılmaz hale getirebilir."));
            else
                info.Checks.Add(new(BiosCheckLevel.Ok, "Doğru anakart", $"MS-{board} — {system.BaseBoardProduct}"));

            // 2) Official source (MSI images carry no signature Windows can check, so the origin is our evidence).
            if (downloadUrl is null)
                info.Checks.Add(new(BiosCheckLevel.Warning, "İndirme kaynağı doğrulanamadı",
                    "Dosyada indirme bilgisi yok (kopyalanmış veya taşınmış olabilir). Yalnızca msi.com'dan indirdiyseniz devam edin."));
            else if (!IsOfficialMsiUrl(downloadUrl))
                info.Checks.Add(new(BiosCheckLevel.Error, "MSI dışı kaynak",
                    $"Dosya {SafeHost(downloadUrl)} adresinden indirilmiş. BIOS yalnızca MSI'nin resmi sitesinden indirilmelidir."));
            else
                info.Checks.Add(new(BiosCheckLevel.Ok, "MSI resmi sunucusu", SafeHost(downloadUrl)));

            // 3) Version.
            var cmp = CompareVersions(version, system.BiosVersion);
            info.Checks.Add(cmp switch
            {
                > 0 => new(BiosCheckLevel.Ok, "Daha yeni sürüm", $"Kurulu {system.BiosVersion} → {version}"),
                0 => new(BiosCheckLevel.Warning, "Bu sürüm zaten kurulu", $"Kurulu BIOS da {version}; güncellemeye gerek yok."),
                < 0 => new(BiosCheckLevel.Warning, "Daha eski sürüm", $"Kurulu {system.BiosVersion}, dosya {version}. Eski sürüme dönmek yalnızca bilinçli yapılmalı."),
                null => new(BiosCheckLevel.Warning, "Sürüm karşılaştırılamadı", $"Kurulu: {system.BiosVersion ?? "?"}, dosya: {version}"),
            });

            // 4) Plausible image size.
            if (image.Length is < MinImage or > MaxImage)
                info.Checks.Add(new(BiosCheckLevel.Error, "Beklenmeyen dosya boyutu", $"{Format.Bytes(image.Length)}; MSI BIOS görüntüleri 8-32 MB olur."));
            return info;
        }
    }

    private static string SafeHost(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : url;

    /// <summary>MSI release notes repeat in Chinese; keep the first (English) block.</summary>
    internal static string TrimNotes(string text)
    {
        var cut = text.IndexOf("[Below information", StringComparison.OrdinalIgnoreCase);
        var s = (cut > 0 ? text[..cut] : text).Replace("\r", "");
        return Regex.Replace(s, @"-{5,}\n?", "").Trim();
    }

    // ---------------------------------------------------------------- finding packages and drives

    /// <summary>MSI BIOS zips for this board in the Downloads folder, newest first ("7B89v2P3.zip").</summary>
    public static IReadOnlyList<string> FindCandidates(SystemInfo system, string? folder = null)
    {
        var board = BoardIdFrom(system);
        folder ??= DownloadsFolder();
        if (board is null || folder is null || !Directory.Exists(folder)) return [];
        return new DirectoryInfo(folder).EnumerateFiles($"{board}v*.zip")
            .OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.FullName).ToList();
    }

    public static string? DownloadsFolder()
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) == 0)
        {
            try { return Marshal.PtrToStringUni(p); }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return Directory.Exists(fallback) ? fallback : null;
    }

    public static IReadOnlyList<UsbDrive> ListUsbDrives() =>
        DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Removable && d.IsReady)
            .Select(d => new UsbDrive(d.RootDirectory.FullName, d.VolumeLabel, d.DriveFormat, d.AvailableFreeSpace, d.TotalSize))
            .ToList();

    /// <summary>Why this drive cannot be used, or null when it can.</summary>
    public static string? ValidateDrive(UsbDrive drive, long imageSize)
    {
        if (!drive.IsFat32)
            return $"{drive.Root.TrimEnd('\\')} {drive.FileSystem} biçiminde; M-Flash FAT32 ister. Belleği Dosya Gezgini'nden FAT32 olarak biçimlendirin " +
                   "(içindeki her şey silinir; DriverPilot bunu sizin yerinize yapmaz).";
        if (drive.FreeBytes < imageSize + (1L << 20))
            return $"{drive.Root.TrimEnd('\\')} üzerinde yeterli boş alan yok ({Format.Bytes(drive.FreeBytes)}; gereken {Format.Bytes(imageSize)}).";
        return null;
    }

    /// <summary>
    /// Copies the BIOS image to the root of <paramref name="targetRoot"/> and verifies the copy byte-for-byte via SHA-256.
    /// Drive suitability (removable, FAT32, space) is checked by the caller with <see cref="ValidateDrive"/>.
    /// </summary>
    public static async Task<BiosPrepareResult> CopyImageAsync(BiosPackageInfo package, string targetRoot, CancellationToken ct = default)
    {
        if (!package.CanPrepare) return new(false, "Paket kontrolleri başarısız; USB hazırlanmadı.");
        var target = Path.Combine(targetRoot, package.ImageEntry!);
        var temp = target + ".tmp";
        byte[] sourceHash;
        try
        {
            using (var zip = ZipFile.OpenRead(package.ZipPath))
            {
                var entry = zip.Entries.Single(e => e.Name.Equals(package.ImageEntry, StringComparison.OrdinalIgnoreCase));
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var src = entry.Open())
                await using (var dst = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, FileOptions.WriteThrough))
                {
                    var buffer = new byte[1 << 20];
                    int n;
                    while ((n = await src.ReadAsync(buffer, ct)) > 0)
                    {
                        hash.AppendData(buffer, 0, n);
                        await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                    }
                }
                sourceHash = hash.GetHashAndReset();
            }
            File.Move(temp, target, overwrite: true);

            byte[] copyHash;
            await using (var check = File.OpenRead(target)) copyHash = await SHA256.HashDataAsync(check, ct);
            if (!copyHash.AsSpan().SequenceEqual(sourceHash))
                return new(false, "Kopya doğrulanamadı (USB bellek hatalı olabilir). Başka bir bellek deneyin.", target);
            Log.Info($"BIOS USB'ye hazırlandı: {target} (SHA-256 {Convert.ToHexString(copyHash)})");
            return new(true, $"{package.ImageEntry} USB belleğe kopyalandı ve doğrulandı.", target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch { /* ignore */ }
            Log.Warn($"BIOS USB'ye kopyalanamadı: {ex.Message}");
            return new(false, $"Kopyalama başarısız: {ex.Message}");
        }
    }

    /// <summary>The M-Flash steps shown after the stick is ready.</summary>
    public static IReadOnlyList<string> MFlashSteps(string imageName) =>
    [
        "Açık programlarınızı kaydedip kapatın. USB bellek takılı kalsın (tercihen arka paneldeki bir USB 2.0 girişine).",
        "Bilgisayarı yeniden başlatın ve açılışta Delete tuşuna basarak BIOS'a girin.",
        "M-FLASH'ı seçin ve 'Evet' deyin; bilgisayar flash moduna geçer.",
        $"USB bellekteki {imageName} dosyasını seçin ve onaylayın.",
        "Güncelleme birkaç dakika sürer. Bitene kadar bilgisayarı kapatmayın, elektriğin kesilmemesine dikkat edin.",
        "Bilgisayar kendini yeniden başlatır. BIOS ayarları varsayılana döner: XMP/EXPO (RAM hızı), fan eğrileri ve önyükleme sırasını yeniden ayarlayın.",
    ];

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
