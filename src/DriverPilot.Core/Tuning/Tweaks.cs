using System.Text.RegularExpressions;
using DriverPilot.Core.History;
using DriverPilot.Core.Util;
using Microsoft.Win32;

namespace DriverPilot.Core.Tuning;

public interface ITweak
{
    string Id { get; }
    string Name { get; }
    string Description { get; }
    string Category { get; }
    bool RequiresAdmin { get; }
    /// <summary>Text shown when the change only takes effect after sign-out / restart.</summary>
    string? EffectNote { get; }
    bool IsAvailable { get; }
    bool IsApplied();
    void Apply();
    void Revert();
}

public sealed record RegistryValueSpec(RegistryHive Hive, string Path, string Name, object Value, RegistryValueKind Kind);

/// <summary>Original value captured before a tweak was applied (null Value = did not exist).</summary>
public sealed class SavedValue
{
    public string Hive { get; set; } = "";
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Value { get; set; }
    public string? Kind { get; set; }
}

/// <summary>Persists original values so tweaks can always be reverted, even after app reinstall.</summary>
public static class TweakState
{
    private static readonly object Gate = new();

    public static Dictionary<string, List<SavedValue>> Load()
    {
        lock (Gate)
        {
            try
            {
                return File.Exists(AppPaths.TweakStateFile)
                    ? Json.Deserialize<Dictionary<string, List<SavedValue>>>(File.ReadAllText(AppPaths.TweakStateFile)) ?? new()
                    : new();
            }
            catch { return new(); }
        }
    }

    public static void Save(Dictionary<string, List<SavedValue>> state)
    {
        lock (Gate) File.WriteAllText(AppPaths.TweakStateFile, Json.Serialize(state));
    }
}

public sealed class RegistryTweak : ITweak
{
    private readonly RegistryValueSpec[] _values;

    public RegistryTweak(string id, string name, string description, string category, params RegistryValueSpec[] values)
    {
        Id = id; Name = name; Description = description; Category = category; _values = values;
    }

    public string Id { get; }
    public string Name { get; }
    public string Description { get; }
    public string Category { get; }
    public string? EffectNote { get; init; }
    public bool RequiresAdmin => _values.Any(v => v.Hive == RegistryHive.LocalMachine);
    public bool IsAvailable { get; init; } = true;

    public bool IsApplied() => _values.All(v =>
    {
        using var key = Open(v.Hive, v.Path, false);
        var cur = key?.GetValue(v.Name);
        return cur is not null && string.Equals(Convert.ToString(cur), Convert.ToString(v.Value), StringComparison.OrdinalIgnoreCase);
    });

    public void Apply()
    {
        if (RequiresAdmin) Elevation.Require(Name);
        var state = TweakState.Load();
        if (!state.ContainsKey(Id))
        {
            state[Id] = _values.Select(v =>
            {
                using var key = Open(v.Hive, v.Path, false);
                var cur = key?.GetValue(v.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                return new SavedValue
                {
                    Hive = v.Hive.ToString(), Path = v.Path, Name = v.Name,
                    Value = cur is null ? null : Convert.ToString(cur),
                    Kind = cur is null ? null : key!.GetValueKind(v.Name).ToString(),
                };
            }).ToList();
            TweakState.Save(state);
        }
        foreach (var v in _values)
        {
            using var key = Open(v.Hive, v.Path, true)!;
            key.SetValue(v.Name, v.Value, v.Kind);
        }
        Log.Info($"Ayar uygulandı: {Name}");
    }

    public void Revert()
    {
        if (RequiresAdmin) Elevation.Require(Name);
        var state = TweakState.Load();
        if (!state.TryGetValue(Id, out var saved))
            throw new InvalidOperationException($"\"{Name}\" DriverPilot dışında açılmış; geri yüklenecek orijinal değer kaydı yok. Windows Ayarları'ndan değiştirebilirsiniz.");
        foreach (var s in saved)
        {
            var hive = Enum.Parse<RegistryHive>(s.Hive);
            using var key = Open(hive, s.Path, true)!;
            if (s.Value is null) key.DeleteValue(s.Name, false);
            else
            {
                var kind = Enum.Parse<RegistryValueKind>(s.Kind ?? "String");
                object value = kind switch
                {
                    RegistryValueKind.DWord => unchecked((int)Convert.ToInt64(s.Value)),
                    RegistryValueKind.QWord => Convert.ToInt64(s.Value),
                    _ => s.Value,
                };
                key.SetValue(s.Name, value, kind);
            }
        }
        state.Remove(Id);
        TweakState.Save(state);
        Log.Info($"Ayar geri alındı: {Name}");
    }

    private static RegistryKey? Open(RegistryHive hive, string path, bool write)
    {
        var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        return write ? root.CreateSubKey(path, true) : root.OpenSubKey(path, false);
    }
}

/// <summary>Switches the active power plan to High performance and back.</summary>
public sealed class PowerPlanTweak : ITweak
{
    public const string HighPerformance = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    public const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";

    public string Id => "power-high";
    public string Name => "Yüksek performans güç planı";
    public string Description => "İşlemcinin düşük güç durumlarına inmesini azaltır. Masaüstü için önerilir; dizüstünde pil süresini kısaltır.";
    public string Category => "Performans";
    public bool RequiresAdmin => false;
    public string? EffectNote => null;
    public bool IsAvailable => ListPlans().ContainsKey(HighPerformance);

    public bool IsApplied() => string.Equals(ActivePlan(), HighPerformance, StringComparison.OrdinalIgnoreCase);

    public void Apply()
    {
        var state = TweakState.Load();
        if (!state.ContainsKey(Id))
        {
            state[Id] = [new SavedValue { Name = "ActivePlan", Value = ActivePlan() }];
            TweakState.Save(state);
        }
        PowerCfg($"/setactive {HighPerformance}");
    }

    public void Revert()
    {
        var state = TweakState.Load();
        var previous = state.TryGetValue(Id, out var s) ? s.FirstOrDefault()?.Value : null;
        PowerCfg($"/setactive {previous ?? Balanced}");
        state.Remove(Id);
        TweakState.Save(state);
    }

    public static string? ActivePlan()
    {
        var r = PowerCfg("/getactivescheme");
        var m = GuidRegex.Match(r.StdOut);
        return m.Success ? m.Value.ToLowerInvariant() : null;
    }

    /// <summary>GUID → localized plan name.</summary>
    public static Dictionary<string, string> ListPlans()
    {
        var r = PowerCfg("/list");
        var plans = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in r.StdOut.Split('\n'))
        {
            var m = GuidRegex.Match(line);
            if (!m.Success) continue;
            var name = Regex.Match(line, @"\(([^)]*)\)").Groups[1].Value;
            plans[m.Value.ToLowerInvariant()] = name;
        }
        return plans;
    }

    private static readonly Regex GuidRegex = new(@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

    private static ProcessResult PowerCfg(string args) =>
        ProcessRunner.RunAsync(ProcessRunner.SystemTool("powercfg.exe"), args, TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
}

public static class TweakCatalog
{
    private const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";

    public static List<ITweak> All() =>
    [
        new PowerPlanTweak(),
        new RegistryTweak("startup-delay", "Başlangıç gecikmesini kaldır",
            "Windows açılışında başlangıç uygulamalarının 10 saniyeye kadar bekletilmesini kapatır.", "Performans",
            new RegistryValueSpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", 0, RegistryValueKind.DWord))
        { EffectNote = "Sonraki oturum açılışında etkili olur." },
        new RegistryTweak("game-mode", "Oyun Modu", "Oyun oynarken arka plan etkinliklerini azaltan Windows Oyun Modu'nu açar.", "Performans",
            new RegistryValueSpec(RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1, RegistryValueKind.DWord),
            new RegistryValueSpec(RegistryHive.CurrentUser, @"Software\Microsoft\GameBar", "AllowAutoGameMode", 1, RegistryValueKind.DWord)),
        new RegistryTweak("menu-delay", "Daha hızlı menüler", "Alt menülerin açılma gecikmesini 400 ms'den 100 ms'ye düşürür.", "Arayüz",
            new RegistryValueSpec(RegistryHive.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay", "100", RegistryValueKind.String))
        { EffectNote = "Oturumu kapatıp açınca etkili olur." },
        new RegistryTweak("visual-performance", "Görsel efektleri azalt",
            "Animasyon ve gölgeleri kapatarak eski bilgisayarlarda arayüzü hızlandırır.", "Arayüz",
            new RegistryValueSpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", 2, RegistryValueKind.DWord))
        { EffectNote = "Oturumu kapatıp açınca etkili olur." },
        new RegistryTweak("start-suggestions", "Öneri ve reklamları kapat",
            "Başlat menüsü önerilerini, kilit ekranı ipuçlarını ve otomatik yüklenen önerilen uygulamaları kapatır.", "Gizlilik",
            new RegistryValueSpec(RegistryHive.CurrentUser, Cdm, "SubscribedContent-338388Enabled", 0, RegistryValueKind.DWord),
            new RegistryValueSpec(RegistryHive.CurrentUser, Cdm, "SubscribedContent-338389Enabled", 0, RegistryValueKind.DWord),
            new RegistryValueSpec(RegistryHive.CurrentUser, Cdm, "SubscribedContent-353694Enabled", 0, RegistryValueKind.DWord),
            new RegistryValueSpec(RegistryHive.CurrentUser, Cdm, "SubscribedContent-353696Enabled", 0, RegistryValueKind.DWord),
            new RegistryValueSpec(RegistryHive.CurrentUser, Cdm, "SystemPaneSuggestionsEnabled", 0, RegistryValueKind.DWord),
            new RegistryValueSpec(RegistryHive.CurrentUser, Cdm, "SilentInstalledAppsEnabled", 0, RegistryValueKind.DWord)),
        new RegistryTweak("advertising-id", "Reklam kimliğini kapat", "Uygulamaların size özel reklam için reklam kimliği kullanmasını engeller.", "Gizlilik",
            new RegistryValueSpec(RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, RegistryValueKind.DWord)),
        new RegistryTweak("hags", "Donanım hızlandırmalı GPU zamanlaması",
            "Desteklenen ekran kartlarında gecikmeyi azaltabilir (NVIDIA GTX 10 serisi ve üstü, AMD RX 5000 ve üstü).", "Performans",
            new RegistryValueSpec(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2, RegistryValueKind.DWord))
        { EffectNote = "Yeniden başlatma gerekir." },
    ];

    public static void Apply(ITweak t, HistoryStore? history = null)
    {
        t.Apply();
        (history ?? new HistoryStore()).Add(new HistoryEntry { Kind = HistoryKind.Tweak, Title = t.Name, Success = true, Details = t.Id });
    }

    public static void Revert(ITweak t, HistoryStore? history = null)
    {
        t.Revert();
        (history ?? new HistoryStore()).Add(new HistoryEntry { Kind = HistoryKind.TweakRevert, Title = t.Name, Success = true, Details = t.Id });
    }
}
