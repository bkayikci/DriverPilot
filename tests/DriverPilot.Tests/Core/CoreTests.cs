using DriverPilot.Core.Cleanup;
using DriverPilot.Core.Inventory;
using DriverPilot.Core.Models;
using DriverPilot.Core.Policy;
using DriverPilot.Core.Providers;
using DriverPilot.Core.Scanning;
using DriverPilot.Core.Tuning;

namespace DriverPilot.Tests.Core;

public class DriverVersionTests
{
    [Theory]
    [InlineData("32.0.16.1664", "32.0.15.6094", 1)]
    [InlineData("1.0.4.7057", "1.0.4.55794", -1)]
    [InlineData("10.0", "10.0.0.0", 0)]
    [InlineData("2.2.0.133", "2.2.0.133", 0)]
    [InlineData("A07", "A10", -1)]
    public void Compare(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(DriverVersion.Parse(a).CompareTo(DriverVersion.Parse(b))));

    [Fact]
    public void ParsesInfDriverVer()
    {
        var (date, version) = DriverVersion.ParseDriverVer("04/05/2024 2.2.0.133");
        Assert.Equal(new DateTime(2024, 4, 5), date);
        Assert.Equal("2.2.0.133", version.ToString());
    }

    [Fact]
    public void DateWinsOverVersion_LikeWindowsRanking()
    {
        Assert.True(DriverVersion.IsNewer(new DateTime(2025, 1, 1), DriverVersion.Parse("1.0"), new DateTime(2024, 1, 1), DriverVersion.Parse("9.0")));
        Assert.False(DriverVersion.IsNewer(new DateTime(2023, 1, 1), DriverVersion.Parse("9.0"), new DateTime(2024, 1, 1), DriverVersion.Parse("1.0")));
        Assert.True(DriverVersion.IsNewer(new DateTime(2024, 1, 1), DriverVersion.Parse("1.1"), new DateTime(2024, 1, 1), DriverVersion.Parse("1.0")));
    }

    [Fact]
    public void EmptyVersionIsSafe() => Assert.True(DriverVersion.Parse(null).IsEmpty);
}

public class VendorDetectorTests
{
    [Theory]
    [InlineData("Dell Inc.", OemVendor.Dell)]
    [InlineData("HP", OemVendor.HP)]
    [InlineData("Hewlett-Packard", OemVendor.HP)]
    [InlineData("LENOVO", OemVendor.Lenovo)]
    [InlineData("Micro-Star International Co., Ltd.", OemVendor.Msi)]
    [InlineData("ASUSTeK COMPUTER INC.", OemVendor.Asus)]
    [InlineData("To be filled by O.E.M.", OemVendor.Unknown)]
    public void NormalizesManufacturer(string manufacturer, OemVendor expected) =>
        Assert.Equal(expected, VendorDetector.Normalize(manufacturer));

    [Fact]
    public void DetectsVirtualMachines() =>
        Assert.Equal(OemVendor.VirtualMachine, VendorDetector.Normalize("Microsoft Corporation", "Virtual Machine"));

    [Theory]
    [InlineData(OemVendor.Lenovo, "20XWCTO1WW", null, null, "20XW")]
    [InlineData(OemVendor.Dell, "Latitude 5420", "0A1F", null, "0A1F")]
    [InlineData(OemVendor.HP, "HP EliteBook 840 G8", null, "880d", "880D")]
    [InlineData(OemVendor.Msi, "MS-7B89", "To be filled by O.E.M.", "B450M", null)]
    public void PlatformIds(OemVendor v, string model, string? sku, string? board, string? expected) =>
        Assert.Equal(expected, VendorDetector.PlatformId(v, model, sku, board));

    [Fact]
    public void GpuVendorFromPnpId() =>
        Assert.Equal(GpuVendor.Nvidia, VendorDetector.GpuVendorFrom("x", @"PCI\VEN_10DE&DEV_2489"));
}

public class DriverStoreTests
{
    private static List<DriverPackage> LoadFixture() =>
        DriverStore.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "enum-drivers-devices.xml")));

    [Fact]
    public void ParsesRealPnpUtilOutput()
    {
        var packages = LoadFixture();
        Assert.Equal(24, packages.Count);
        var gpio = packages.Single(p => p.PublishedName == "oem9.inf");
        Assert.Equal("amdgpio2.inf", gpio.OriginalName);
        Assert.Equal(new DateTime(2024, 4, 5), gpio.Date);
        Assert.True(gpio.InUse);
    }

    [Fact]
    public void FindsSupersededNvidiaAudioPackageOnly()
    {
        var obsolete = DriverStoreAnalyzer.FindObsolete(LoadFixture());
        var single = Assert.Single(obsolete);
        Assert.Equal("nvhda.inf", single.Package.OriginalName);
        Assert.False(single.Package.InUse);
        Assert.True(single.Newer.Date >= single.Package.Date);
    }

    [Fact]
    public void NeverSelectsPackagesInUse()
    {
        DriverPackage P(string name, string date, bool inUse) => new()
        {
            PublishedName = name, OriginalName = "x.inf", Provider = "Acme", ClassGuid = "{c}",
            Date = DateTime.Parse(date), Version = DriverVersion.Parse("1.0"),
            Devices = inUse ? [new PackageDevice("PCI\\X", "X", "Started")] : [],
        };
        // Older package is in use, newer one staged but unused: nothing may be deleted.
        var result = DriverStoreAnalyzer.FindObsolete([P("oem1.inf", "2020-01-01", true), P("oem2.inf", "2024-01-01", false)]);
        Assert.Empty(result);
        // Three versions, newest in use: the two older unused ones go.
        result = DriverStoreAnalyzer.FindObsolete([P("oem1.inf", "2020-01-01", false), P("oem2.inf", "2022-01-01", false), P("oem3.inf", "2024-01-01", true)]);
        Assert.Equal(["oem1.inf", "oem2.inf"], result.Select(r => r.Package.PublishedName).Order().ToArray());
    }

    [Fact]
    public void ProviderNamesAreNormalized() =>
        Assert.Equal(DriverStoreAnalyzer.NormalizeProvider("Advanced Micro Devices, Inc."), DriverStoreAnalyzer.NormalizeProvider("Advanced Micro Devices, Inc"));
}

public class SafePathTests
{
    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\SomeRandomFolder")]
    public void RefusesDangerousRoots(string path) => Assert.False(SafePath.IsAllowedRoot(path));

    [Fact]
    public void RefusesUserProfileAndDocuments()
    {
        Assert.False(SafePath.IsAllowedRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.False(SafePath.IsAllowedRoot(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
        Assert.False(SafePath.IsAllowedRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
    }

    [Theory]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData(@"C:\SWSetup")]
    [InlineData(@"C:\NVIDIA")]
    public void AllowsKnownCleanupLocations(string path) => Assert.True(SafePath.IsAllowedRoot(path));

    [Fact]
    public void AllowsUserTemp() => Assert.True(SafePath.IsAllowedRoot(Path.GetTempPath()));
}

public class FolderCleanupTests
{
    [Fact]
    public async Task DeletesOnlyOldFilesAndKeepsRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "dp-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(root, "sub"));
        var oldFile = Path.Combine(root, "sub", "old.tmp");
        var newFile = Path.Combine(root, "new.tmp");
        await File.WriteAllTextAsync(oldFile, new string('x', 1000));
        await File.WriteAllTextAsync(newFile, "y");
        File.SetLastWriteTime(oldFile, DateTime.Now.AddDays(-3));
        var oldEmpty = Directory.CreateDirectory(Path.Combine(root, "old-empty")).FullName;
        Directory.SetCreationTime(oldEmpty, DateTime.Now.AddDays(-3));
        Directory.SetLastWriteTime(oldEmpty, DateTime.Now.AddDays(-3));
        var newEmpty = Directory.CreateDirectory(Path.Combine(root, "new-empty")).FullName;
        try
        {
            var target = new FolderCleanupTarget("t", "t", "t", () => [root]) { MinimumAge = TimeSpan.FromHours(24) };
            var analysis = await target.AnalyzeAsync(CancellationToken.None);
            Assert.Equal(1, analysis.Items);
            Assert.Equal(1000, analysis.Bytes);

            var dry = await target.CleanAsync(dryRun: true, CancellationToken.None);
            Assert.True(File.Exists(oldFile));
            Assert.Equal(1000, dry.BytesFreed);

            var real = await target.CleanAsync(dryRun: false, CancellationToken.None);
            Assert.False(File.Exists(oldFile));
            Assert.True(File.Exists(newFile));
            Assert.True(Directory.Exists(root));
            Assert.False(Directory.Exists(oldEmpty));     // old empty folder removed
            Assert.True(Directory.Exists(newEmpty));      // fresh folder (e.g. a running installer) kept
            Assert.True(Directory.Exists(Path.Combine(root, "sub"))); // just emptied now, so kept until it ages
            Assert.Equal(1, real.ItemsDeleted);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}

public class PolicyTests
{
    [Fact]
    public void BlocksBiosByDefault()
    {
        var p = UpdatePolicy.Default;
        Assert.False(p.IsAllowed(new DriverUpdate { Title = "BIOS", Category = UpdateCategory.Bios }, out var reason));
        Assert.Contains("BIOS", reason);
        Assert.True(p.IsAllowed(new DriverUpdate { Title = "Audio", Category = UpdateCategory.Driver }, out _));
    }

    [Fact]
    public void HonoursExclusionsAndReleaseAge()
    {
        var p = new UpdatePolicy { ExcludedTitlePatterns = ["(?i)realtek"], ExcludedHardwareIds = [@"PCI\VEN_1"], MinimumReleaseAgeDays = 7 };
        Assert.False(p.IsAllowed(new DriverUpdate { Title = "Realtek Audio" }, out _));
        Assert.False(p.IsAllowed(new DriverUpdate { Title = "X", HardwareId = @"pci\ven_1" }, out _));
        Assert.False(p.IsAllowed(new DriverUpdate { Title = "X", NewDate = DateTime.Now.AddDays(-2) }, out _));
        Assert.True(p.IsAllowed(new DriverUpdate { Title = "X", NewDate = DateTime.Now.AddDays(-30) }, out _));
    }
}

public class WindowsUpdateMappingTests
{
    [Theory]
    [InlineData("NVIDIA - Display - 32.0.15.6094", "32.0.15.6094")]
    [InlineData("Logitech - USB - 10/22/2012 12:00:00 AM - 13.80.853.0", "13.80.853.0")]
    [InlineData("SteelSeries ApS Extension Driver Update (1.0.19.0)", "1.0.19.0")]
    public void ExtractsVersionFromTitle(string title, string expected) =>
        Assert.Equal(expected, WindowsUpdateProvider.ExtractVersion(title));

    [Fact]
    public void InboxDriverReplacementIsOptional()
    {
        var inbox = new DeviceInfo { DriverProvider = "Microsoft", DriverInf = "usb.inf", DriverVersion = "10.0.26100.1" };
        Assert.Equal(UpdateSeverity.Optional, WindowsUpdateProvider.ClassifySeverity(inbox, false, DateTime.Now, "13.80.853.0"));
    }

    [Fact]
    public void BrokenDeviceIsCritical()
    {
        var broken = new DeviceInfo { ProblemCode = 28 };
        Assert.Equal(UpdateSeverity.Critical, WindowsUpdateProvider.ClassifySeverity(broken, true, DateTime.Now, "1.0"));
    }

    [Fact]
    public void NewerVendorDriverIsRecommended()
    {
        var vendor = new DeviceInfo { DriverProvider = "Realtek", DriverInf = "oem12.inf", DriverVersion = "6.0.9000.1" };
        Assert.Equal(UpdateSeverity.Recommended, WindowsUpdateProvider.ClassifySeverity(vendor, false, DateTime.Now, "6.0.9500.1"));
        Assert.Equal(UpdateSeverity.Optional, WindowsUpdateProvider.ClassifySeverity(vendor, false, DateTime.Now, "6.0.9000.1"));
    }

    [Fact]
    public void OemDriverWinsOverWindowsUpdateForSameHardware()
    {
        var list = new List<DriverUpdate>
        {
            new() { Id = "wu", Source = "Windows Update", InstallKind = InstallKind.WindowsUpdate, HardwareId = @"PCI\VEN_10DE&DEV_2489" },
            new() { Id = "nv", Source = "NVIDIA", InstallKind = InstallKind.Executable, HardwareId = @"PCI\VEN_10DE&DEV_2489" },
        };
        ScanService.Deduplicate(list);
        Assert.Equal("nv", Assert.Single(list).Id);
    }
}

public class StartupFlagTests
{
    [Theory]
    [InlineData(0x02, true)]
    [InlineData(0x06, true)]
    [InlineData(0x03, false)]
    [InlineData(0x07, false)]
    public void ReadsStartupApprovedFlag(byte flag, bool enabled) => Assert.Equal(enabled, StartupManager.IsEnabledFlag(flag));

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --minimized", @"C:\Program Files\App\app.exe")]
    [InlineData(@"C:\Tools\tool.exe /background", @"C:\Tools\tool.exe")]
    public void ExtractsExecutable(string cmd, string expected) => Assert.Equal(expected, StartupManager.ExtractExecutable(cmd));
}

public class PublisherTrustTests
{
    [Theory]
    [InlineData("Microsoft Windows Hardware Compatibility Publisher", true)]
    [InlineData("Microsoft Corporation", true)]
    [InlineData("Intel Corporation", true)]
    [InlineData("NVIDIA Corporation", true)]
    [InlineData("HP Inc.", true)]
    [InlineData("Lenovo", true)]
    [InlineData("Dell Inc", true)]
    [InlineData("Advanced Micro Devices, Inc.", true)]
    [InlineData("Intelligent Tools LLC", false)]
    [InlineData("Not Microsoft Ltd", false)]
    [InlineData("Dellwood Software", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void MatchesWholeWordAtStart(string? signer, bool expected) =>
        Assert.Equal(expected, DriverPilot.Core.Install.SignatureVerifier.IsTrustedPublisher(signer));
}

public class GhostDeviceTests
{
    private const string Xml = """
        <?xml version="1.0" encoding="utf-8"?>
        <PnpUtil Version="10.0.26200" Command="/enum-devices /disconnected /format xml">
          <Device InstanceId="USBSTOR\Disk&amp;Ven_Kingston&amp;Prod_DataTraveler_3.0\TESTSERIAL0001&amp;0"><DeviceDescription>Kingston DataTraveler 3.0</DeviceDescription><ClassName>DiskDrive</ClassName><Status>Disconnected</Status></Device>
          <Device InstanceId="BTHENUM\{0000110b-0000-1000-8000-00805f9b34fb}_VID&amp;0001\7&amp;1"><DeviceDescription>Kulaklık</DeviceDescription><ClassName>MEDIA</ClassName><Status>Disconnected</Status></Device>
          <Device InstanceId="HID\{00001124-0000-1000-8000-00805f9b34fb}_VID&amp;0002046d\8&amp;2"><DeviceDescription>BT Klavye</DeviceDescription><ClassName>HIDClass</ClassName><Status>Disconnected</Status></Device>
          <Device InstanceId="PCI\VEN_8086&amp;DEV_15B8\3&amp;11"><DeviceDescription>Intel Ethernet</DeviceDescription><ClassName>Net</ClassName><Status>Disconnected</Status></Device>
          <Device InstanceId="DISPLAY\SAM0F9E\5&amp;2"><DeviceDescription>Genel PnP Monitör</DeviceDescription><ClassName>Monitor</ClassName><Status>Disconnected</Status></Device>
        </PnpUtil>
        """;

    [Fact]
    public void OnlyAllowListedNonBluetoothDevicesAreRemovable()
    {
        var list = DriverPilot.Core.Cleanup.GhostDevices.Parse(Xml.Trim());
        Assert.Equal(5, list.Count);
        var removable = list.Where(g => g.Removable).Select(g => g.Description).Order().ToArray();
        Assert.Equal(["Genel PnP Monitör", "Kingston DataTraveler 3.0"], removable);
        Assert.Contains(list, g => g.Description == "BT Klavye" && g.KeepReason == "Bluetooth eşleşmesi");
        Assert.Contains(list, g => g.ClassName == "Net" && !g.Removable);
    }
}

public class TaskXmlTests
{
    [Fact]
    public void BuildsValidWeeklyTaskWithEscapedArguments()
    {
        var xml = DriverPilot.Core.Scheduling.TaskXml.Build("desc & <x>", @"C:\Program Files\DriverPilot\DriverPilot.exe", "--background-check", "MON", "12:00", runAsSystem: false);
        var doc = System.Xml.Linq.XDocument.Parse(xml.Replace("encoding=\"UTF-16\"", ""));
        System.Xml.Linq.XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.NotNull(doc.Descendants(ns + "Monday").SingleOrDefault());
        Assert.Equal("true", doc.Descendants(ns + "StartWhenAvailable").Single().Value);
        Assert.Equal("desc & <x>", doc.Descendants(ns + "Description").Single().Value);
        Assert.Equal("InteractiveToken", doc.Descendants(ns + "LogonType").Single().Value);
    }

    [Fact]
    public void SystemTaskUsesLocalSystemSid()
    {
        var xml = DriverPilot.Core.Scheduling.TaskXml.Build("d", "cmd.exe", "/c x", "SUN", "03:00", runAsSystem: true);
        Assert.Contains("<UserId>S-1-5-18</UserId>", xml);
        Assert.Contains("<Sunday />", xml);
    }

    [Fact]
    public void RejectsUnknownDay() =>
        Assert.Throws<ArgumentException>(() => DriverPilot.Core.Scheduling.TaskXml.Build("d", "c", "", "XYZ", "03:00", false));
}

public class TaskSchedulerLiveTests
{
    [Fact, Trait("Category", "Live")]
    public async Task RegistersQueriesAndDeletesPerUserTask()
    {
        const string name = "DriverPilot Test Gorevi";
        var longPath = Path.Combine(AppContext.BaseDirectory, "DriverPilot.exe");
        Assert.True(longPath.Length > 150, "test should exercise a long path");
        var xml = DriverPilot.Core.Scheduling.TaskXml.Build("test", longPath, "--background-check", "MON", "12:00", runAsSystem: false);
        try
        {
            var r = await DriverPilot.Core.Scheduling.TaskXml.RegisterAsync(name, xml);
            Assert.True(r.ExitCode == 0, r.StdErr + r.StdOut);
            var q = await DriverPilot.Core.Util.ProcessRunner.RunAsync("schtasks.exe", $"/Query /TN \"{name}\" /XML");
            Assert.Contains("--background-check", q.StdOut);
        }
        finally
        {
            await DriverPilot.Core.Util.ProcessRunner.RunAsync("schtasks.exe", $"/Delete /F /TN \"{name}\"");
        }
        var gone = await DriverPilot.Core.Util.ProcessRunner.RunAsync("schtasks.exe", $"/Query /TN \"{name}\"");
        Assert.NotEqual(0, gone.ExitCode);
    }
}

public class FleetReportTests
{
    private static DriverPilot.Core.Reports.MachineReport Report(string pc, DateTime at, int updates) => new()
    {
        GeneratedAt = at,
        System = new SystemInfo { ComputerName = pc, Manufacturer = "Dell Inc.", Model = "Latitude 5420", Vendor = OemVendor.Dell, OsBuild = 26100, BiosVersion = "1.2.3" },
        Updates = Enumerable.Range(0, updates).Select(i => new DriverUpdate { Title = $"u{i}", Severity = UpdateSeverity.Recommended }).ToList(),
        Health = [new DriverPilot.Core.Health.HealthCheck("x", "Disk", DriverPilot.Core.Health.HealthStatus.Critical, "dolu")],
    };

    [Fact]
    public void RoundTripsJsonAndKeepsNewestPerComputer()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dp-fleet-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "pc1-old.json"), Report("PC1", DateTime.Now.AddDays(-3), 5).ToJson());
            File.WriteAllText(Path.Combine(dir, "pc1-new.json"), Report("PC1", DateTime.Now, 1).ToJson());
            File.WriteAllText(Path.Combine(dir, "pc2.json"), Report("PC2", DateTime.Now, 0).ToJson());
            File.WriteAllText(Path.Combine(dir, "junk.json"), "{ not json");

            var (rows, errors) = DriverPilot.Core.Reports.FleetReport.Load(dir);
            Assert.Equal(2, rows.Count);
            Assert.Single(errors);
            var pc1 = rows.Single(r => r.Computer == "PC1");
            Assert.Equal(1, pc1.ImportantUpdates);
            Assert.Equal(1, pc1.Critical);
            Assert.Equal("PC1", rows[0].Computer); // most attention first
            Assert.Contains("PC2", DriverPilot.Core.Reports.FleetReport.ToHtml(rows, errors, dir));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class OemCommandSafetyTests
{
    [Theory]
    [InlineData("\"HpFirmwareUpdRec.exe\" -r -b -s", "\"HpFirmwareUpdRec.exe\" -b -s")]
    [InlineData("\"HpFirmwareUpdRec64.exe\" -s -r", "\"HpFirmwareUpdRec64.exe\" -s")]
    [InlineData("setup.exe /s /rx", "setup.exe /s /rx")]
    public void StripsRebootSwitchOnly(string input, string expected) =>
        Assert.Equal(expected, DriverPilot.Core.Providers.Oem.OemInstall.StripRebootSwitch(input));

    [Theory]
    [InlineData("setup.exe -s", true)]
    [InlineData("\"HPUP.exe\" -s -f", true)]
    [InlineData("setup.exe & calc.exe", false)]
    [InlineData("setup.exe | x", false)]
    [InlineData("setup.exe > out.txt", false)]
    [InlineData("", false)]
    public void RejectsShellMetacharacters(string cmd, bool safe) =>
        Assert.Equal(safe, DriverPilot.Core.Providers.Oem.OemInstall.IsSafeShellCommand(cmd));
}

public class LenovoCommandSafetyTests
{
    [Fact]
    public void OnlyPackageFolderOrWindowsInstallersAreAllowed()
    {
        var pkg = Path.Combine(Path.GetTempPath(), "dp-lenovo-pkg");
        Assert.True(DriverPilot.Core.Providers.Oem.LenovoProvider.IsAllowedExecutable(Path.Combine(pkg, "setup.exe"), pkg));
        Assert.True(DriverPilot.Core.Providers.Oem.LenovoProvider.IsAllowedExecutable(Path.Combine(pkg, "sub", "x.exe"), pkg));
        Assert.True(DriverPilot.Core.Providers.Oem.LenovoProvider.IsAllowedExecutable(DriverPilot.Core.Util.ProcessRunner.SystemTool("msiexec.exe"), pkg));
        Assert.False(DriverPilot.Core.Providers.Oem.LenovoProvider.IsAllowedExecutable(DriverPilot.Core.Util.ProcessRunner.SystemTool("cmd.exe"), pkg));
        Assert.False(DriverPilot.Core.Providers.Oem.LenovoProvider.IsAllowedExecutable(Path.Combine(pkg + "-evil", "setup.exe"), pkg));
        Assert.False(DriverPilot.Core.Providers.Oem.LenovoProvider.IsAllowedExecutable(Path.Combine(pkg, "..", "setup.exe"), pkg));
    }
}

public class SecureStoreTests
{
    [Fact]
    public void AclIsProtectedAndGrantsUsersReadOnly()
    {
        var acl = DriverPilot.Core.Util.SecureStore.BuildAcl();
        Assert.True(acl.AreAccessRulesProtected);
        var rules = acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
            .Cast<System.Security.AccessControl.FileSystemAccessRule>().ToList();
        Assert.Equal(3, rules.Count);
        var users = rules.Single(r => r.IdentityReference.Value == "S-1-5-32-545");
        Assert.Equal(0, (int)(users.FileSystemRights & System.Security.AccessControl.FileSystemRights.WriteData));
        Assert.Contains(rules, r => r.IdentityReference.Value == "S-1-5-18" && r.FileSystemRights.HasFlag(System.Security.AccessControl.FileSystemRights.FullControl));
        Assert.Contains(rules, r => r.IdentityReference.Value == "S-1-5-32-544" && r.FileSystemRights.HasFlag(System.Security.AccessControl.FileSystemRights.FullControl));
    }

    [Fact]
    public void PurgesEntriesOwnedByNonAdminUsers()
    {
        // Files created by this (non-elevated) test run are owned by the current user, i.e. "foreign".
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "dp-secure-" + Guid.NewGuid().ToString("N")[..8]));
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "Cache", "Oem", "HP"));
            File.WriteAllText(Path.Combine(root.FullName, "Cache", "Oem", "HP", "planted.cab"), "x");
            File.WriteAllText(Path.Combine(root.FullName, "bakim.cmd"), "evil");
            if (DriverPilot.Core.Util.Elevation.IsAdministrator) return; // elevated runs own files as Administrators
            var removed = DriverPilot.Core.Util.SecureStore.PurgeForeignEntries(root);
            Assert.Equal(2, removed); // the "Cache" folder (with its content) and bakim.cmd
            Assert.Empty(root.EnumerateFileSystemInfos());
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void OnlySystemAdminsAndTrustedInstallerAreTrustedOwners()
    {
        Assert.True(DriverPilot.Core.Util.SecureStore.IsTrustedOwner(new System.Security.Principal.SecurityIdentifier("S-1-5-18")));
        Assert.True(DriverPilot.Core.Util.SecureStore.IsTrustedOwner(new System.Security.Principal.SecurityIdentifier("S-1-5-32-544")));
        Assert.False(DriverPilot.Core.Util.SecureStore.IsTrustedOwner(new System.Security.Principal.SecurityIdentifier("S-1-5-32-545")));
        // The current user's own files are trusted only while elevated (an admin with UAC off owns what it creates);
        // a standard user must never be a trusted owner. CI runners run tests elevated, desktops usually do not.
        Assert.Equal(DriverPilot.Core.Util.Elevation.IsAdministrator,
            DriverPilot.Core.Util.SecureStore.IsTrustedOwner(System.Security.Principal.WindowsIdentity.GetCurrent().User));
    }
}

public class InstallReconcileTests
{
    private static readonly ProviderInstallResult Failed = new(false, false, "NVIDIA kurulumu başarısız (çıkış kodu -2147024891).", -2147024891);

    [Fact]
    public void FailedInstallerButNewerDriverOnDevice_IsSuccess()
    {
        var r = DriverPilot.Core.Install.InstallEngine.ReconcileWithDevice(Failed, ("oem15.inf", "32.0.16.1664"), ("oem24.inf", "32.0.16.2140"));
        Assert.True(r.Success);
        Assert.Contains("32.0.16.2140", r.Message);
        Assert.Contains("-2147024891", r.Message);
    }

    [Fact]
    public void FailedInstallerAndUnchangedDriver_StaysFailed()
    {
        var r = DriverPilot.Core.Install.InstallEngine.ReconcileWithDevice(Failed, ("oem15.inf", "32.0.16.1664"), ("oem15.inf", "32.0.16.1664"));
        Assert.False(r.Success);
    }

    [Fact]
    public void OlderDriverOrUnknownState_StaysFailed()
    {
        Assert.False(DriverPilot.Core.Install.InstallEngine.ReconcileWithDevice(Failed, ("oem24.inf", "32.0.16.2140"), ("oem15.inf", "32.0.16.1664")).Success);
        Assert.False(DriverPilot.Core.Install.InstallEngine.ReconcileWithDevice(Failed, null, ("oem24.inf", "32.0.16.2140")).Success);
        Assert.False(DriverPilot.Core.Install.InstallEngine.ReconcileWithDevice(Failed, ("oem15.inf", "32.0.16.1664"), null).Success);
    }

    [Fact]
    public void SuccessfulResult_IsUntouched()
    {
        var ok = new ProviderInstallResult(true, true, "Kuruldu.");
        Assert.Same(ok, DriverPilot.Core.Install.InstallEngine.ReconcileWithDevice(ok, ("a", "1.0"), ("b", "2.0")));
    }
}

public class LiveDriverInfoTests
{
    [Fact]
    public void UnknownDevice_ReturnsNull() =>
        Assert.Null(LiveDriverInfo.Get(@"PCI\VEN_FFFF&DEV_FFFF\DOES-NOT-EXIST"));

    [Fact, Trait("Category", "Live")]
    public void PresentDevices_MatchPnpManager()
    {
        // Every device with a third-party package must report the same INF live as Device Manager does.
        var devices = DeviceInventory.Collect().Where(d => d.UsesThirdPartyPackage).ToList();
        Assert.NotEmpty(devices);
        foreach (var d in devices)
        {
            var live = LiveDriverInfo.Get(d.InstanceId);
            Assert.NotNull(live);
            Assert.Equal(d.DriverInf, live!.Inf, ignoreCase: true);
            Assert.False(string.IsNullOrEmpty(live.Version));
        }
    }
}

public class HistoryRollbackMarkTests
{
    private static DriverPilot.Core.History.HistoryEntry Install(string id, DateTime t) => new()
    {
        Id = id, Time = t, Kind = DriverPilot.Core.History.HistoryKind.DriverInstall, Title = "GeForce 621.40",
        Success = true, DeviceInstanceId = "PCI\\GPU", BackupPath = Path.GetTempPath(),
    };

    [Fact]
    public void RollbackOf_HidesRollbackButton()
    {
        var install = Install("a1", new DateTime(2026, 11, 29, 22, 36, 0));
        var rb = new DriverPilot.Core.History.HistoryEntry { Id = "r1", Time = install.Time.AddMinutes(6), Kind = DriverPilot.Core.History.HistoryKind.DriverRollback,
            Title = "Geri alma: GeForce 621.40", Success = true, RollbackOf = "a1", DeviceInstanceId = "PCI\\GPU" };
        Assert.True(install.CanRollback);
        DriverPilot.Core.History.HistoryStore.MarkRolledBack([rb, install]);
        Assert.False(install.CanRollback);
        Assert.Equal("Başarılı (geri alındı)", install.ResultText);
    }

    [Fact]
    public void LegacyRollback_MatchesLatestEarlierInstallOnly_AndFailedRollbackDoesNot()
    {
        var older = Install("a0", new DateTime(2026, 11, 29, 20, 0, 0));
        var newer = Install("a1", new DateTime(2026, 11, 29, 22, 36, 0));
        var failed = new DriverPilot.Core.History.HistoryEntry { Id = "r0", Time = newer.Time.AddMinutes(1), Kind = DriverPilot.Core.History.HistoryKind.DriverRollback,
            Title = "Geri alma: GeForce 621.40", Success = false, DeviceInstanceId = "PCI\\GPU" };
        DriverPilot.Core.History.HistoryStore.MarkRolledBack([failed, newer, older]);
        Assert.True(newer.CanRollback);

        var ok = new DriverPilot.Core.History.HistoryEntry { Id = "r1", Time = newer.Time.AddMinutes(6), Kind = DriverPilot.Core.History.HistoryKind.DriverRollback,
            Title = "Geri alma: GeForce 621.40", Success = true, DeviceInstanceId = "PCI\\GPU" };
        DriverPilot.Core.History.HistoryStore.MarkRolledBack([ok, newer, older]);
        Assert.False(newer.CanRollback);
        Assert.True(older.CanRollback);
    }
}
