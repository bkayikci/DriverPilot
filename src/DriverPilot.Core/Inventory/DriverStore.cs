using System.Xml.Linq;
using DriverPilot.Core.Models;
using DriverPilot.Core.Util;

namespace DriverPilot.Core.Inventory;

/// <summary>Wraps pnputil.exe for reading and changing the Windows DriverStore.</summary>
public static class DriverStore
{
    private static string PnpUtil => ProcessRunner.SystemTool("pnputil.exe");

    /// <summary>Enumerates third-party driver packages with the devices that use them.</summary>
    public static async Task<List<DriverPackage>> EnumerateAsync(CancellationToken ct = default)
    {
        // /output-file writes proper UTF-8 regardless of the console code page.
        var tmp = Path.Combine(Path.GetTempPath(), $"driverpilot-enum-{Guid.NewGuid():N}.xml");
        try
        {
            var r = await ProcessRunner.RunAsync(PnpUtil, $"/enum-drivers /devices /format xml /output-file \"{tmp}\"",
                TimeSpan.FromMinutes(2), ct);
            string xml;
            if (File.Exists(tmp)) xml = await File.ReadAllTextAsync(tmp, ct);
            else if (r.StdOut.TrimStart().StartsWith('<')) xml = r.StdOut;
            else throw new InvalidOperationException($"pnputil çıktısı okunamadı (kod {r.ExitCode}): {r.StdErr}{r.StdOut}");
            return Parse(xml);
        }
        finally
        {
            try { File.Delete(tmp); } catch { /* ignore */ }
        }
    }

    public static List<DriverPackage> Parse(string xml)
    {
        var doc = XDocument.Parse(xml);
        var list = new List<DriverPackage>();
        foreach (var d in doc.Root?.Elements("Driver") ?? [])
        {
            var (date, version) = DriverVersion.ParseDriverVer((string?)d.Element("DriverVersion"));
            list.Add(new DriverPackage
            {
                PublishedName = (string?)d.Attribute("DriverName") ?? "",
                OriginalName = ((string?)d.Element("OriginalName") ?? "").Trim(),
                Provider = ((string?)d.Element("ProviderName") ?? "").Trim(),
                ClassName = ((string?)d.Element("ClassName") ?? "").Trim(),
                ClassGuid = ((string?)d.Element("ClassGuid") ?? "").Trim().ToLowerInvariant(),
                Version = version,
                Date = date,
                Signer = (string?)d.Element("SignerName"),
                Devices = d.Element("Devices")?.Elements("Device")
                    .Select(x => new PackageDevice(
                        (string?)x.Attribute("InstanceId") ?? "",
                        (string?)x.Element("DeviceDescription"),
                        (string?)x.Element("Status")))
                    .ToList() ?? [],
            });
        }
        return list;
    }

    public static async Task<ProcessResult> ExportAsync(string publishedName, string targetDir, CancellationToken ct = default)
    {
        ValidatePublishedName(publishedName);
        Directory.CreateDirectory(targetDir);
        return await ProcessRunner.RunAsync(PnpUtil, $"/export-driver {publishedName} \"{targetDir}\"", TimeSpan.FromMinutes(5), ct);
    }

    /// <summary>Removes a package from the store. Never forces: packages in use are refused by Windows.</summary>
    public static async Task<ProcessResult> DeleteAsync(string publishedName, CancellationToken ct = default)
    {
        ValidatePublishedName(publishedName);
        return await ProcessRunner.RunAsync(PnpUtil, $"/delete-driver {publishedName}", TimeSpan.FromMinutes(5), ct);
    }

    /// <summary>
    /// Removes a package and uninstalls it from the devices using it, so Windows re-selects the best remaining
    /// driver. Used only by rollback for the package an update itself installed. Still never uses /force.
    /// </summary>
    public static async Task<ProcessResult> DeleteAndUninstallAsync(string publishedName, CancellationToken ct = default)
    {
        ValidatePublishedName(publishedName);
        return await ProcessRunner.RunAsync(PnpUtil, $"/delete-driver {publishedName} /uninstall", TimeSpan.FromMinutes(10), ct);
    }

    /// <summary>Adds (and installs on matching devices) every INF under a folder.</summary>
    public static async Task<ProcessResult> AddAndInstallAsync(string infPathOrFolder, CancellationToken ct = default)
    {
        var target = Directory.Exists(infPathOrFolder)
            ? $"\"{Path.Combine(infPathOrFolder, "*.inf")}\" /subdirs"
            : $"\"{infPathOrFolder}\"";
        return await ProcessRunner.RunAsync(PnpUtil, $"/add-driver {target} /install", TimeSpan.FromMinutes(20), ct);
    }

    public static async Task<ProcessResult> RemoveDeviceAsync(string instanceId, CancellationToken ct = default) =>
        await ProcessRunner.RunAsync(PnpUtil, $"/remove-device \"{instanceId}\"", TimeSpan.FromMinutes(2), ct);

    /// <summary>pnputil exit codes: 0 ok, 3010 reboot required, 259 (no more items / nothing to do).</summary>
    public static bool IsSuccess(int exitCode) => exitCode is 0 or 3010 or 259;

    private static void ValidatePublishedName(string name)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^oem\d+\.inf$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new ArgumentException($"Geçersiz sürücü paketi adı: {name}. Sadece oemNN.inf paketleri işlenebilir.");
    }
}
