using System.IO.Compression;
using DriverPilot.Core.Bios;
using DriverPilot.Core.Models;

namespace DriverPilot.Tests.Core;

public sealed class BiosPackageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dp-bios-").FullName;
    private const string Official = "https://download-2.msi.com/bos_exe/mb/7B89v2P3.zip";

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* ignore */ }
    }

    private static SystemInfo Board(string product = "B450M MORTAR MAX (MS-7B89)", string bios = "2.H0") => new()
    {
        IsCustomBuild = true, Vendor = OemVendor.Msi, BaseBoardManufacturer = "Micro-Star International Co., Ltd.",
        BaseBoardProduct = product, Model = "MS-7B89", BiosVersion = bios,
    };

    private string Zip(string name, params (string Entry, int Size)[] entries)
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, Guid.NewGuid().ToString("N")[..8])).FullName, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var rnd = new Random(42);
        foreach (var (entry, size) in entries)
        {
            using var s = zip.CreateEntry(entry).Open();
            if (entry.EndsWith(".txt"))
            {
                var text = "-------\nB450M MORTAR MAX (MS-7B89) V2.P3 BIOS Release\n-------\n1. This is AMI BIOS release\n\n[Below information is Traditional Chinese language]\nA. ...";
                s.Write(System.Text.Encoding.UTF8.GetBytes(text));
            }
            else
            {
                var data = new byte[size];
                rnd.NextBytes(data);
                s.Write(data);
            }
        }
        return path;
    }

    private string GoodZip(string image = "E7B89AMS.2P3") => Zip("7B89v2P3.zip", ("7B89v2x.txt", 0), (image, 8 << 20));

    [Fact]
    public void BoardId_And_Versions()
    {
        Assert.Equal("7B89", MsiBiosPackage.BoardIdFrom(Board()));
        Assert.Null(MsiBiosPackage.BoardIdFrom(new SystemInfo { BaseBoardProduct = "PRIME B550-PLUS", Model = "System Product Name" }));
        Assert.Equal("2.P3", MsiBiosPackage.FormatVersion("2p3"));
        Assert.True(MsiBiosPackage.CompareVersions("2.P3", "2.H0") > 0);
        Assert.True(MsiBiosPackage.CompareVersions("2.90", "2.H0") < 0); // MSI counts 0-9 then A-Z
        Assert.Equal(0, MsiBiosPackage.CompareVersions("2.H0", "2h0"));
        Assert.Null(MsiBiosPackage.CompareVersions("2.P3", "1.0.12"));
    }

    [Theory]
    [InlineData(Official, true)]
    [InlineData("https://www.msi.com/Motherboard/B450M-MORTAR-MAX/support", true)]
    [InlineData("https://msi.com.evil.example/7B89v2P3.zip", false)]
    [InlineData("https://evilmsi.com/7B89v2P3.zip", false)]
    [InlineData("ftp://download.msi.com/x.zip", false)]
    [InlineData(null, false)]
    public void OfficialSourceDetection(string? url, bool expected) => Assert.Equal(expected, MsiBiosPackage.IsOfficialMsiUrl(url));

    [Fact]
    public void GoodPackage_FromMsi_CanBePrepared()
    {
        var info = MsiBiosPackage.Inspect(GoodZip(), Board(), Official);
        Assert.True(info.CanPrepare);
        Assert.Equal("7B89", info.BoardId);
        Assert.Equal("2.P3", info.Version);
        Assert.Equal("E7B89AMS.2P3", info.ImageEntry);
        Assert.All(info.Checks, c => Assert.Equal(BiosCheckLevel.Ok, c.Level));
        Assert.StartsWith("B450M MORTAR MAX", info.ReleaseNotes);
        Assert.DoesNotContain("Chinese", info.ReleaseNotes);
    }

    [Fact]
    public void WrongBoard_IsBlocked()
    {
        var info = MsiBiosPackage.Inspect(GoodZip("E7C02AMS.1A0"), Board(), Official);
        Assert.False(info.CanPrepare);
        Assert.Contains(info.Checks, c => c.Level == BiosCheckLevel.Error && c.Detail.Contains("MS-7C02"));
    }

    [Fact]
    public void UnknownBoard_IsBlocked() =>
        Assert.False(MsiBiosPackage.Inspect(GoodZip(), Board(product: "Unknown"), Official) is { CanPrepare: true } i && i.BoardId is null);

    [Fact]
    public void NonMsiSource_IsBlocked_MissingSource_IsOnlyAWarning()
    {
        Assert.False(MsiBiosPackage.Inspect(GoodZip(), Board(), "https://bios-mirror.example/7B89v2P3.zip").CanPrepare);
        var copied = MsiBiosPackage.Inspect(GoodZip(), Board(), null);
        Assert.True(copied.CanPrepare);
        Assert.Contains(copied.Checks, c => c.Level == BiosCheckLevel.Warning && c.Title.Contains("kaynağı"));
    }

    [Fact]
    public void SameOrOlderVersion_Warns()
    {
        var same = MsiBiosPackage.Inspect(GoodZip(), Board(bios: "2.P3"), Official);
        Assert.Contains(same.Checks, c => c.Level == BiosCheckLevel.Warning && c.Title.Contains("zaten"));
        var older = MsiBiosPackage.Inspect(GoodZip(), Board(bios: "2.Q0"), Official);
        Assert.Contains(older.Checks, c => c.Level == BiosCheckLevel.Warning && c.Title.Contains("eski"));
    }

    [Fact]
    public void ZeroOrTwoImages_AreBlocked()
    {
        Assert.False(MsiBiosPackage.Inspect(Zip("a.zip", ("readme.txt", 0)), Board(), Official).CanPrepare);
        Assert.False(MsiBiosPackage.Inspect(Zip("b.zip", ("E7B89AMS.2P3", 8 << 20), ("E7B89AMS.2P2", 8 << 20)), Board(), Official).CanPrepare);
        Assert.False(MsiBiosPackage.Inspect(Zip("c.zip", ("E7B89AMS.2P3", 1024)), Board(), Official).CanPrepare); // implausible size
        File.WriteAllText(Path.Combine(_dir, "bad.zip"), "not a zip");
        Assert.False(MsiBiosPackage.Inspect(Path.Combine(_dir, "bad.zip"), Board(), Official).CanPrepare);
    }

    [Fact]
    public async Task CopyImage_WritesVerifiedCopyToRoot()
    {
        var info = MsiBiosPackage.Inspect(GoodZip(), Board(), Official);
        var usb = Directory.CreateDirectory(Path.Combine(_dir, "usb")).FullName;
        var r = await MsiBiosPackage.CopyImageAsync(info, usb);
        Assert.True(r.Success, r.Message);
        Assert.Equal(Path.Combine(usb, "E7B89AMS.2P3"), r.TargetFile);
        Assert.Equal(8 << 20, new FileInfo(r.TargetFile!).Length);
        Assert.Empty(Directory.GetFiles(usb, "*.tmp"));
    }

    [Fact]
    public async Task CopyImage_RefusesBlockedPackage()
    {
        var info = MsiBiosPackage.Inspect(GoodZip("E7C02AMS.1A0"), Board(), Official);
        var usb = Directory.CreateDirectory(Path.Combine(_dir, "usb2")).FullName;
        Assert.False((await MsiBiosPackage.CopyImageAsync(info, usb)).Success);
        Assert.Empty(Directory.GetFiles(usb));
    }

    [Fact]
    public void DriveValidation()
    {
        Assert.Null(MsiBiosPackage.ValidateDrive(new UsbDrive(@"E:\", "BIOS", "FAT32", 4L << 30, 8L << 30), 32 << 20));
        Assert.Contains("FAT32", MsiBiosPackage.ValidateDrive(new UsbDrive(@"E:\", "", "NTFS", 4L << 30, 8L << 30), 32 << 20));
        Assert.Contains("boş alan", MsiBiosPackage.ValidateDrive(new UsbDrive(@"E:\", "", "FAT32", 10L << 20, 8L << 30), 32 << 20));
    }

    [Fact]
    public void FindCandidates_NewestFirst_OnlyThisBoard()
    {
        var older = Path.Combine(_dir, "7B89v2H0.zip");
        var newer = Path.Combine(_dir, "7B89v2P3.zip");
        File.WriteAllText(older, "x");
        File.WriteAllText(newer, "x");
        File.WriteAllText(Path.Combine(_dir, "7C02v1A0.zip"), "x");
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddDays(-30));
        Assert.Equal([newer, older], MsiBiosPackage.FindCandidates(Board(), _dir));
    }

    [Fact]
    public void DownloadUrl_IsReadFromMarkOfTheWeb()
    {
        var f = GoodZip();
        File.WriteAllText(f + ":Zone.Identifier", $"[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://www.msi.com/\r\nHostUrl={Official}\r\n");
        Assert.Equal(Official, MsiBiosPackage.ReadDownloadUrl(f));
        Assert.Contains(MsiBiosPackage.Inspect(f, Board()).Checks, c => c.Title == "MSI resmi sunucusu");
    }
}
