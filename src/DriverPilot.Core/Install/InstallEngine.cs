using DriverPilot.Core.History;
using DriverPilot.Core.Inventory;
using DriverPilot.Core.Models;
using DriverPilot.Core.Providers;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Install;

public sealed class InstallOptions
{
    public bool DryRun { get; init; }
    public bool CreateRestorePoint { get; init; } = true;
    public bool BackupDrivers { get; init; } = true;
    /// <summary>BIOS updates additionally require this explicit opt-in (on top of policy).</summary>
    public bool AllowBios { get; init; }
    /// <summary>Stop the batch on the first failure.</summary>
    public bool StopOnError { get; init; }
}

/// <summary>
/// One status line of a batch. <see cref="Index"/> is 1-based within the batch; 0 for an update that was dropped
/// before the batch ran (BIOS without opt-in, no mains power, no restore point).
/// </summary>
public sealed record InstallProgress(int Index, int Total, DriverUpdate Update, string Message)
{
    /// <summary>Set on the last report of an update, as soon as it is finished: its final result.</summary>
    public InstallOutcome? Outcome { get; init; }
}

/// <summary>Calls the handler synchronously on the reporting thread.</summary>
internal sealed class RelayProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}

public sealed record InstallOutcome(DriverUpdate Update, bool Success, bool RebootRequired, string Message, string? BackupPath);

public sealed class InstallReport
{
    public List<InstallOutcome> Outcomes { get; } = [];
    public RestorePointResult? RestorePoint { get; set; }
    public bool DryRun { get; init; }
    public bool RebootRequired => Outcomes.Any(o => o.RebootRequired);
    public int Succeeded => Outcomes.Count(o => o.Success);
    public int Failed => Outcomes.Count(o => !o.Success);
}

/// <summary>
/// Safe install pipeline: restore point → backup current driver packages → provider install → history.
/// </summary>
public sealed class InstallEngine
{
    private readonly IReadOnlyDictionary<string, IDriverProvider> _providers;
    private readonly HistoryStore _history;

    public InstallEngine(IEnumerable<IDriverProvider> providers, HistoryStore? history = null)
    {
        _providers = providers.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        _history = history ?? new HistoryStore();
    }

    public async Task<InstallReport> InstallAsync(
        IReadOnlyList<DriverUpdate> updates,
        ScanContext scan,
        InstallOptions options,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        var report = new InstallReport { DryRun = options.DryRun };
        if (updates.Count == 0) return report;

        if (!options.DryRun) Elevation.Require("Sürücü kurulumu");

        // BIOS needs an explicit opt-in. BIOS/firmware run last, so a flasher that restarts the PC cannot cut a batch short.
        var batch = updates.Where(u => u.Category != UpdateCategory.Bios || options.AllowBios)
            .OrderBy(u => u.IsBiosOrFirmware ? 1 : 0).ThenBy(u => u.Category == UpdateCategory.Bios ? 1 : 0)
            .ToList();
        // Every outcome is reported the moment it is known, so the UI can mark that update done while the rest still run.
        void Finish(InstallOutcome outcome, int index, int total)
        {
            report.Outcomes.Add(outcome);
            progress?.Report(new InstallProgress(index, total, outcome.Update, outcome.Message) { Outcome = outcome });
        }

        foreach (var skipped in updates.Where(u => !batch.Contains(u)))
            Finish(new InstallOutcome(skipped, false, false, "BIOS güncellemesi için ayrıca onay gerekiyor (--allow-bios).", null), 0, updates.Count);

        void Drop(IEnumerable<DriverUpdate> items, string why)
        {
            foreach (var u in items.ToList())
            {
                Finish(new InstallOutcome(u, false, false, why, null), 0, updates.Count);
                batch.Remove(u);
            }
        }

        // Flashing on battery can brick a laptop: require mains power for BIOS and firmware.
        if (batch.Any(u => u.IsBiosOrFirmware) && !Power.IsOnMainsPower())
            Drop(batch.Where(u => u.IsBiosOrFirmware), "BIOS/firmware güncellemesi için şarj adaptörünü takın.");

        if (options.CreateRestorePoint && batch.Count > 0)
        {
            report.RestorePoint = options.DryRun
                ? new RestorePointResult(true, "Deneme modu: geri yükleme noktası oluşturulacaktı.")
                : await Task.Run(() => RestorePoint.Create($"DriverPilot - {batch.Count} sürücü güncellemesi"), ct);
            // Without a restore point, ordinary drivers can still be rolled back from our own backup,
            // but BIOS/firmware cannot: do not flash them without a safety net.
            if (report.RestorePoint is { Created: false })
                Drop(batch.Where(u => u.IsBiosOrFirmware), $"Geri yükleme noktası oluşturulamadığı için atlandı: {report.RestorePoint.Message}");
        }

        for (var i = 0; i < batch.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var u = batch[i];
            var index = i + 1;

            // A previous installer exceeded its timeout and is still running (we never kill installers):
            // starting another one — let alone a BIOS flasher — on top of it is unsafe. Stop the batch.
            if (!options.DryRun && ProcessRunner.IsOrphanedInstallerRunning())
            {
                var restIndex = index;
                foreach (var rest in batch.Skip(i))
                    Finish(new InstallOutcome(rest, false, false, "Önceki bir yükleyici hâlâ çalışıyor; kalan güncellemeler ertelendi. O bitince yeniden deneyin.", null),
                        restIndex++, batch.Count);
                break;
            }
            void Report(string m) => progress?.Report(new InstallProgress(index, batch.Count, u, m));

            if (!_providers.TryGetValue(u.Source, out var provider))
            {
                Finish(new InstallOutcome(u, false, false, $"Sağlayıcı bulunamadı: {u.Source}", null), index, batch.Count);
                continue;
            }

            Report("Hazırlanıyor...");
            string? backup = null;
            var device = FindTargetDevice(u, scan);
            var driverBefore = !options.DryRun && device is not null ? CurrentDriver(device.InstanceId) : null;
            if (options.BackupDrivers)
            {
                Report("Mevcut sürücü yedekleniyor...");
                backup = await BackupCurrentDriverAsync(device, options.DryRun, ct);
            }

            // Fresh, unpredictable work folder per run (inside the ACL-protected data folder when elevated).
            var work = Path.Combine(AppPaths.Downloads, Sanitize(u.Source), $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..28]);
            ProviderInstallResult result;
            try
            {
                Report(options.DryRun ? "Deneme modu: kurulum simüle ediliyor..." : "Kuruluyor...");
                // Cancellation is honoured *between* updates only: killing a running installer
                // (worst case a firmware flasher) mid-way can leave the device unusable.
                result = await provider.InstallAsync(u, new InstallContext
                {
                    Scan = scan,
                    DryRun = options.DryRun,
                    WorkDirectory = work,
                    // Forward straight to the caller's progress (which marshals to its own thread): a Progress<T> here
                    // would add a second asynchronous hop, so a late step could arrive after the update's outcome.
                    Progress = new RelayProgress<string>(Report),
                }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Log.Error($"Kurulum hatası: {u.Title}", ex);
                result = new ProviderInstallResult(false, false, ex.Message);
            }

            // The device is the source of truth, not the installer's exit code: e.g. the NVIDIA package can install the
            // display driver and still exit with 0x80070005 because an optional component failed.
            var driverAfter = !options.DryRun && device is not null ? CurrentDriver(device.InstanceId) : null;
            result = ReconcileWithDevice(result, driverBefore, driverAfter);

            var outcome = new InstallOutcome(u, result.Success, result.RebootRequired, result.Message, backup);
            // Remember exactly what ended up on the device, so a later rollback can tell whether it is still ours.
            var installed = result.Success ? driverAfter : null;
            _history.Add(new HistoryEntry
            {
                InstalledInf = installed?.Inf,
                InstalledDriverVersion = installed?.Version,
                Kind = HistoryKind.DriverInstall,
                Title = u.Title,
                Success = result.Success,
                DryRun = options.DryRun,
                Details = $"{u.Source}: {result.Message}",
                BackupPath = backup,
                DeviceInstanceId = device?.InstanceId ?? u.DeviceInstanceId,
                OldVersion = u.CurrentVersion,
                NewVersion = u.NewVersion,
                RebootRequired = result.RebootRequired,
            });
            Log.Info($"{(result.Success ? "OK" : "HATA")}: {u.Title} — {result.Message}");
            Finish(outcome, index, batch.Count);

            if (!result.Success && options.StopOnError) break;
        }
        return report;
    }

    /// <summary>
    /// An installer that reports failure although the device now runs a newer driver package did install the driver
    /// (typically an optional component failed). Report it as a success with a warning, so history records the
    /// installed package and the update can be rolled back.
    /// </summary>
    internal static ProviderInstallResult ReconcileWithDevice(ProviderInstallResult result,
        (string? Inf, string? Version)? before, (string? Inf, string? Version)? after)
    {
        if (result.Success || before is not { } b || after is not { } a) return result;
        var vb = DriverVersion.Parse(b.Version);
        var va = DriverVersion.Parse(a.Version);
        if (vb.IsEmpty || va.IsEmpty || !(va > vb)) return result;
        return result with
        {
            Success = true,
            Message = $"Sürücü güncellendi ({b.Version} → {a.Version}), ancak kurulum programı bir hata bildirdi: {result.Message}",
        };
    }

    private static DeviceInfo? FindTargetDevice(DriverUpdate u, ScanContext scan) =>
        u.DeviceInstanceId is not null
            ? scan.Devices.FirstOrDefault(d => d.InstanceId.Equals(u.DeviceInstanceId, StringComparison.OrdinalIgnoreCase))
            : u.HardwareId is not null ? scan.FindDevice(u.HardwareId) : null;

    /// <summary>Exports the third-party package currently bound to the target device so it can be restored.</summary>
    private static async Task<string?> BackupCurrentDriverAsync(DeviceInfo? device, bool dryRun, CancellationToken ct)
    {
        if (device is null || !device.UsesThirdPartyPackage) return null;

        var dir = Path.Combine(AppPaths.Backups, $"{DateTime.Now:yyyyMMdd-HHmmss}-{device.DriverInf}");
        if (dryRun) return dir;
        var r = await DriverStore.ExportAsync(device.DriverInf!, dir, ct);
        if (!r.Success)
        {
            Log.Warn($"Sürücü yedeği alınamadı ({device.DriverInf}): {r.StdOut}{r.StdErr}");
            return null;
        }
        return dir;
    }

    /// <summary>
    /// Rolls a driver update back. Plug and Play never replaces a driver with an older-ranked one, so merely
    /// re-adding the backup does nothing. Instead: stage the backup, then remove the package the update
    /// installed with /uninstall so Windows falls back to the best remaining driver (the backup), and verify.
    /// </summary>
    public async Task<ProviderInstallResult> RollbackAsync(HistoryEntry entry, bool dryRun, CancellationToken ct = default)
    {
        if (!entry.CanRollback)
            return new ProviderInstallResult(false, false, "Bu kayıt için yedek bulunmuyor.");
        if (string.IsNullOrEmpty(entry.DeviceInstanceId))
            return new ProviderInstallResult(false, false, "Hangi aygıtın güncellendiği bilinmiyor; Aygıt Yöneticisi > Sürücüyü Geri Al kullanın.");
        if (dryRun)
            return new ProviderInstallResult(true, false, $"Deneme modu: {entry.BackupPath} depoya eklenecek, yeni paket kaldırılacak ve aygıt önceki sürücüye dönecekti.");
        Elevation.Require("Sürücü geri alma");

        // Elevated rollback only trusts backups inside the ACL-protected machine folder (history entries are
        // also read from the user's own profile, which unelevated code can write).
        var backupFull = Path.GetFullPath(entry.BackupPath!);
        if (!backupFull.StartsWith(Path.GetFullPath(AppPaths.Backups).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            return Record(entry, false, false, $"Yedek klasörü korumalı veri klasörünün dışında; güvenlik için kullanılmadı: {backupFull}");

        var before = CurrentDriver(entry.DeviceInstanceId);
        if (before is null)
            return Record(entry, false, false, "Aygıt şu anda bağlı değil; geri alma için aygıtı bağlayın.");
        if (entry.OldVersion is not null && DriverVersion.Parse(before.Value.Version) == DriverVersion.Parse(entry.OldVersion))
            return Record(entry, true, false, "Aygıt zaten önceki sürücü sürümünde.");

        if (before.Value.Inf is not { } inf || !inf.StartsWith("oem", StringComparison.OrdinalIgnoreCase))
            return Record(entry, false, false, "Aygıt şu anda bir Windows yerleşik sürücüsü kullanıyor; kaldırılacak üçüncü taraf paket yok.");

        // Only remove the package *our* update installed. If the driver changed since (e.g. Windows Update
        // replaced it), removing the current package would undo something else.
        if (entry.InstalledInf is not null && !inf.Equals(entry.InstalledInf, StringComparison.OrdinalIgnoreCase) ||
            entry.InstalledDriverVersion is not null && DriverVersion.Parse(before.Value.Version) != DriverVersion.Parse(entry.InstalledDriverVersion))
            return Record(entry, false, false, $"Aygıtın sürücüsü bu güncellemeden sonra değişmiş (şu an {inf} {before.Value.Version}); otomatik geri alma yapılmadı.");
        if (entry.InstalledInf is null)
            return Record(entry, false, false, "Bu kurulumda hangi paketin kurulduğu kaydedilmemiş; güvenli geri alma yapılamıyor. Aygıt Yöneticisi > Sürücüyü Geri Al kullanın.");

        // /uninstall removes the package from *every* device bound to it; refuse if it is shared.
        var package = (await DriverStore.EnumerateAsync(ct)).FirstOrDefault(p => p.PublishedName.Equals(inf, StringComparison.OrdinalIgnoreCase));
        var others = package?.Devices.Where(d => !d.InstanceId.Equals(entry.DeviceInstanceId, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
        if (others.Count > 0)
            return Record(entry, false, false, $"{inf} paketi başka aygıtlarca da kullanılıyor ({string.Join(", ", others.Select(o => o.Description ?? o.InstanceId).Take(3))}); onları etkilememek için otomatik geri alma yapılmadı.");

        var stage = await ProcessRunner.RunAsync(ProcessRunner.SystemTool("pnputil.exe"),
            $"/add-driver \"{Path.Combine(backupFull, "*.inf")}\" /subdirs", TimeSpan.FromMinutes(10), ct);
        if (!DriverStore.IsSuccess(stage.ExitCode))
            return Record(entry, false, false, $"Yedek sürücü depoya eklenemedi (kod {stage.ExitCode}).");

        var removal = await DriverStore.DeleteAndUninstallAsync(inf, ct);
        var after = CurrentDriver(entry.DeviceInstanceId);
        var reboot = removal.ExitCode == 3010;
        var changed = after is { } a && DriverVersion.Parse(a.Version) != DriverVersion.Parse(before.Value.Version);
        if (!DriverStore.IsSuccess(removal.ExitCode) || removal.ExitCode == 259)
            return Record(entry, false, reboot, $"Yeni sürücü paketi ({inf}) kaldırılamadı (kod {removal.ExitCode}).");
        if (!changed && !reboot)
            return Record(entry, false, false, $"Paket kaldırıldı ama aygıt sürümü değişmedi ({before.Value.Version}). Aygıt Yöneticisi'nden kontrol edin.");
        return Record(entry, true, reboot, reboot
            ? "Önceki sürücüye dönülüyor; tamamlanması için yeniden başlatın."
            : $"Önceki sürücü geri yüklendi: {after?.Version}.");
    }

    private ProviderInstallResult Record(HistoryEntry entry, bool ok, bool reboot, string message)
    {
        _history.Add(new HistoryEntry
        {
            Kind = HistoryKind.DriverRollback,
            Title = $"Geri alma: {entry.Title}",
            RollbackOf = entry.Id,
            Success = ok,
            Details = message,
            DeviceInstanceId = entry.DeviceInstanceId,
            OldVersion = entry.NewVersion,
            NewVersion = entry.OldVersion,
            RebootRequired = reboot,
        });
        Log.Info($"Geri alma ({entry.Title}): {message}");
        return new ProviderInstallResult(ok, reboot, message);
    }

    private static (string? Inf, string? Version)? CurrentDriver(string instanceId)
    {
        // Live PnP state, not WMI: Win32_PnPSignedDriver can report the previous package for minutes after a change.
        var d = LiveDriverInfo.Get(instanceId);
        return d is null ? null : (d.Inf, d.Version);
    }

    private static string Sanitize(string s) =>
        string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c));
}

public static class Power
{
    /// <summary>
    /// True on desktops (no battery) and on laptops plugged into mains power. Uses GetSystemPowerStatus, which
    /// reports the AC line state directly instead of guessing from per-battery status codes.
    /// </summary>
    public static bool IsOnMainsPower()
    {
        if (!GetSystemPowerStatus(out var s)) return false; // unknown → be safe
        const byte noBattery = 128;
        if (s.BatteryFlag == 255) return s.ACLineStatus == 1; // unknown battery state: require AC
        if ((s.BatteryFlag & noBattery) != 0) return true;
        return s.ACLineStatus == 1;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
}
