using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Providers;

/// <summary>
/// Finds and installs driver updates through the Windows Update Agent COM API.
/// Works on every Windows PC regardless of manufacturer, so it is the baseline provider.
/// </summary>
public sealed class WindowsUpdateProvider : IDriverProvider
{
    private const string Criteria = "IsInstalled=0 and Type='Driver' and IsHidden=0";

    /// <summary>0 = default (honours WSUS policy), 2 = force Windows Update, 3 = other service.</summary>
    public int ServerSelection { get; init; }

    public string Name => "Windows Update";

    public bool IsApplicable(SystemInfo system) => true;

    public Task<IReadOnlyList<DriverUpdate>> FindUpdatesAsync(ScanContext context, CancellationToken ct) =>
        StaThread.Run<IReadOnlyList<DriverUpdate>>(() => Search(context), ct);

    private List<DriverUpdate> Search(ScanContext context)
    {
        dynamic session = CreateSession();
        dynamic searcher = session.CreateUpdateSearcher();
        searcher.ServerSelection = ServerSelection;
        searcher.Online = true;
        Log.Info("Windows Update sürücü araması başlatıldı (bu işlem bir-iki dakika sürebilir)...");
        dynamic result = searcher.Search(Criteria);
        var updates = new List<DriverUpdate>();
        int count = result.Updates.Count;
        for (var i = 0; i < count; i++)
        {
            dynamic u = result.Updates.Item(i);
            try
            {
                updates.Add(Map(u, context));
            }
            catch (Exception ex)
            {
                Log.Warn($"Windows Update kaydı okunamadı: {ex.Message}");
            }
        }
        Log.Info($"Windows Update: {updates.Count} sürücü güncellemesi bulundu.");
        return updates;
    }

    private DriverUpdate Map(dynamic u, ScanContext context)
    {
        string hwid = SafeString(() => (string)u.DriverHardwareID) ?? "";
        var device = string.IsNullOrEmpty(hwid) ? null : context.FindDevice(hwid);
        DateTime? newDate = SafeValue(() => (DateTime?)u.DriverVerDate);
        string title = (string)u.Title;
        var newVersion = ExtractVersion(title);
        var driverClass = SafeString(() => (string)u.DriverClass);
        var isFirmware = string.Equals(driverClass, "Firmware", StringComparison.OrdinalIgnoreCase);
        decimal size = SafeValue(() => (decimal?)u.MaxDownloadSize) ?? 0;
        int rebootBehavior = SafeValue(() => (int?)u.InstallationBehavior.RebootBehavior) ?? 0;
        var browseOnly = SafeValue(() => (bool?)u.BrowseOnly) == true;

        return new DriverUpdate
        {
            Id = (string)u.Identity.UpdateID,
            Title = title,
            Source = Name,
            Category = isFirmware ? UpdateCategory.Firmware : UpdateCategory.Driver,
            Severity = ClassifySeverity(device, browseOnly, newDate, newVersion),
            InstallKind = InstallKind.WindowsUpdate,
            DeviceName = device?.Name ?? SafeString(() => (string)u.DriverModel),
            DeviceInstanceId = device?.InstanceId,
            HardwareId = hwid,
            DeviceClass = driverClass,
            Manufacturer = SafeString(() => (string)u.DriverManufacturer) ?? SafeString(() => (string)u.DriverProvider),
            CurrentVersion = device?.DriverVersion,
            CurrentDate = device?.DriverDate,
            NewVersion = newVersion,
            NewDate = newDate,
            SizeBytes = (long)size,
            RebootRequired = rebootBehavior != 0,
            InfoUrl = SafeString(() => (string)u.SupportUrl),
            Description = SafeString(() => (string)u.Description),
        };
    }

    /// <summary>
    /// Driver titles come in several shapes: "NVIDIA - Display - 32.0.15.6094",
    /// "Logitech - USB - 10/22/2012 12:00:00 AM - 13.80.853.0", "SteelSeries ApS Extension Driver Update (1.0.19.0)".
    /// The last dotted number is the driver version.
    /// </summary>
    internal static string? ExtractVersion(string title)
    {
        var matches = System.Text.RegularExpressions.Regex.Matches(title, @"\d+(?:\.\d+){1,3}");
        return matches.Count > 0 ? matches[^1].Value : null;
    }

    /// <summary>
    /// Windows Update offers many "optional" vendor drivers that merely replace a working in-box driver
    /// (often with an older one). Only flag an update as recommended when it fixes a broken device or
    /// replaces an existing vendor driver with a newer one.
    /// </summary>
    internal static UpdateSeverity ClassifySeverity(DeviceInfo? device, bool browseOnly, DateTime? newDate, string? newVersion)
    {
        if (device is { IsMissingDriver: true } || device is { HasProblem: true }) return UpdateSeverity.Critical;
        if (device is not null)
        {
            var inbox = string.Equals(device.DriverProvider, "Microsoft", StringComparison.OrdinalIgnoreCase) && !device.UsesThirdPartyPackage;
            if (inbox) return UpdateSeverity.Optional;
            var current = Models.DriverVersion.Parse(device.DriverVersion);
            var candidate = Models.DriverVersion.Parse(newVersion);
            if (!current.IsEmpty && !candidate.IsEmpty && candidate <= current) return UpdateSeverity.Optional;
        }
        if (newDate is { } d && d < DateTime.Now.AddYears(-8)) return UpdateSeverity.Optional;
        return browseOnly && device is null ? UpdateSeverity.Optional : UpdateSeverity.Recommended;
    }

    public Task<ProviderInstallResult> InstallAsync(DriverUpdate update, InstallContext context, CancellationToken ct)
    {
        if (context.DryRun)
            return Task.FromResult(new ProviderInstallResult(true, false, "Deneme modu: Windows Update üzerinden kurulacaktı."));
        Elevation.Require("Windows Update sürücü kurulumu");
        return StaThread.Run(() => Install(update, context), ct);
    }

    private ProviderInstallResult Install(DriverUpdate update, InstallContext context)
    {
        dynamic session = CreateSession();
        dynamic searcher = session.CreateUpdateSearcher();
        searcher.ServerSelection = ServerSelection;
        dynamic found = searcher.Search($"UpdateID='{update.Id}'");
        if (found.Updates.Count == 0)
            return new ProviderInstallResult(false, false, "Güncelleme artık Windows Update'te bulunamadı.");

        dynamic coll = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl")!)!;
        dynamic item = found.Updates.Item(0);
        if (!(bool)item.EulaAccepted) item.AcceptEula();
        coll.Add(item);

        context.Progress?.Report("İndiriliyor (Windows Update)...");
        dynamic downloader = session.CreateUpdateDownloader();
        downloader.Updates = coll;
        dynamic dl = downloader.Download();
        int dlCode = dl.ResultCode;
        if (dlCode is not (2 or 3))
            return new ProviderInstallResult(false, false, $"İndirme başarısız (sonuç kodu {dlCode}).", dlCode);

        context.Progress?.Report("Kuruluyor (Windows Update)...");
        dynamic installer = session.CreateUpdateInstaller();
        installer.Updates = coll;
        dynamic res = installer.Install();
        int code = res.ResultCode;
        bool reboot = res.RebootRequired;
        // OperationResultCode: 2 = Succeeded, 3 = SucceededWithErrors, 4 = Failed, 5 = Aborted
        return code is 2 or 3
            ? new ProviderInstallResult(true, reboot, reboot ? "Kuruldu, yeniden başlatma gerekiyor." : "Kuruldu.", code)
            : new ProviderInstallResult(false, reboot, $"Kurulum başarısız (sonuç kodu {code}, HRESULT 0x{(int)res.HResult:X8}).", code);
    }

    private static dynamic CreateSession()
    {
        var type = Type.GetTypeFromProgID("Microsoft.Update.Session")
                   ?? throw new InvalidOperationException("Windows Update Agent bulunamadı.");
        dynamic session = Activator.CreateInstance(type)!;
        session.ClientApplicationID = "DriverPilot";
        return session;
    }

    private static string? SafeString(Func<string?> f)
    {
        try { var s = f(); return string.IsNullOrWhiteSpace(s) ? null : s; } catch { return null; }
    }

    private static T? SafeValue<T>(Func<T?> f)
    {
        try { return f(); } catch { return default; }
    }
}

/// <summary>Runs work on a dedicated STA thread (required by several COM APIs).</summary>
public static class StaThread
{
    public static Task<T> Run<T>(Func<T> work, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                tcs.TrySetResult(work());
            }
            catch (OperationCanceledException) { tcs.TrySetCanceled(ct); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        })
        { IsBackground = true, Name = "DriverPilot-STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ct.Register(() => tcs.TrySetCanceled(ct));
        return tcs.Task;
    }
}
