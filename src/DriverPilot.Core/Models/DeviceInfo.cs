namespace DriverPilot.Core.Models;

public sealed class DeviceInfo
{
    public string InstanceId { get; init; } = "";
    public string Name { get; init; } = "";
    public string? ClassName { get; init; }
    public string? ClassGuid { get; init; }
    public string? Manufacturer { get; init; }
    public IReadOnlyList<string> HardwareIds { get; init; } = [];
    public IReadOnlyList<string> CompatibleIds { get; init; } = [];
    public string? Status { get; init; }
    /// <summary>Config Manager error code (0 = working properly, 28 = no driver, 10 = cannot start...).</summary>
    public int ProblemCode { get; init; }

    public string? DriverInf { get; init; }
    public string? DriverProvider { get; init; }
    public string? DriverVersion { get; init; }
    public DateTime? DriverDate { get; init; }
    public bool? DriverSigned { get; init; }

    public bool HasProblem => ProblemCode != 0;
    public bool IsMissingDriver => ProblemCode == 28 || ProblemCode == 1 || ProblemCode == 18;
    public bool UsesThirdPartyPackage => DriverInf is not null &&
        DriverInf.StartsWith("oem", StringComparison.OrdinalIgnoreCase);

    public string ProblemDescription => ProblemCodes.Describe(ProblemCode);

    public bool MatchesHardwareId(string id) =>
        HardwareIds.Any(h => string.Equals(h, id, StringComparison.OrdinalIgnoreCase)) ||
        CompatibleIds.Any(h => string.Equals(h, id, StringComparison.OrdinalIgnoreCase));
}

public static class ProblemCodes
{
    public static string Describe(int code) => code switch
    {
        0 => "Çalışıyor",
        1 => "Yanlış yapılandırılmış (Kod 1)",
        3 => "Sürücü bozuk veya bellek yetersiz (Kod 3)",
        10 => "Aygıt başlatılamıyor (Kod 10)",
        12 => "Yeterli kaynak bulunamıyor (Kod 12)",
        14 => "Yeniden başlatma gerekiyor (Kod 14)",
        18 => "Sürücü yeniden yüklenmeli (Kod 18)",
        19 => "Kayıt defteri bilgisi bozuk (Kod 19)",
        21 => "Aygıt kaldırılıyor (Kod 21)",
        22 => "Aygıt devre dışı (Kod 22)",
        24 => "Aygıt yok veya düzgün çalışmıyor (Kod 24)",
        28 => "Sürücü yüklü değil (Kod 28)",
        31 => "Sürücü yüklenemedi (Kod 31)",
        32 => "Sürücü hizmeti devre dışı (Kod 32)",
        37 => "Sürücü başlatılamadı (Kod 37)",
        39 => "Sürücü bozuk veya eksik (Kod 39)",
        43 => "Aygıt sorun bildirdi ve durduruldu (Kod 43)",
        45 => "Aygıt bağlı değil (Kod 45)",
        48 => "Sürücü engellendi (Kod 48)",
        52 => "Sürücü imzası doğrulanamadı (Kod 52)",
        _ => $"Sorun kodu {code}",
    };
}
