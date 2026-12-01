using DriverPilot.Core.Bios;

namespace DriverPilot.Tests.Core;

public sealed class BiosSettingsTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"dp-bios-settings-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        try { File.Delete(_file); } catch { /* ignore */ }
    }

    private static BiosSettingsSnapshot Snap(string bios, int? ram = 3000, int? cpu = 4200, bool? sb = true, bool? tpm = true, bool? virt = true,
        DateTime? time = null) => new()
    {
        Time = time ?? DateTime.Now, BiosVersion = bios, RamSpeedMts = ram, CpuMhz = cpu, SecureBoot = sb, Tpm = tpm, Virtualization = virt,
    };

    [Fact]
    public void Compare_ListsEveryResetSetting_TheWayThisPcWasReset()
    {
        // Before the 2.P3 update: OC RAM/CPU and Secure Boot on. After: defaults.
        var changes = BiosSettings.Compare(Snap("2.H0"), Snap("2.P3", ram: 2667, cpu: 3600, sb: false));
        Assert.Equal(["RAM hızı", "Güvenli Önyükleme (Secure Boot)", "İşlemci hızı (ölçülen)"], changes.Select(c => c.Setting));
        Assert.Contains("3000", changes[0].Hint);
        Assert.Contains("Valorant", changes[1].Hint);
        Assert.True(changes[0].Important);
        Assert.False(changes[2].Important); // measured clock is approximate
    }

    [Fact]
    public void Compare_IgnoresNoiseImprovementsAndUnknowns()
    {
        Assert.Empty(BiosSettings.Compare(Snap("2.H0"), Snap("2.P3", ram: 2990, cpu: 4100)));      // within tolerance
        Assert.Empty(BiosSettings.Compare(Snap("2.H0", sb: false), Snap("2.P3", sb: true)));       // turned on is fine
        Assert.Empty(BiosSettings.Compare(Snap("2.H0", ram: null, sb: null, tpm: null), Snap("2.P3", ram: 2667, sb: false, tpm: false)));
        Assert.Single(BiosSettings.Compare(Snap("2.H0"), Snap("2.P3", tpm: false)), c => c.Setting == "TPM");
    }

    [Fact]
    public void BeforeUpdate_OnlyWhenLatestSnapshotIsFromAnotherBiosVersion()
    {
        var old = Snap("2.H0", time: DateTime.Now.AddDays(-1));
        Assert.Same(old, BiosSettings.BeforeUpdate([old], "2.P3"));
        Assert.Null(BiosSettings.BeforeUpdate([old], "2.H0"));                                   // no update happened
        Assert.Null(BiosSettings.BeforeUpdate([old, Snap("2.P3")], "2.P3"));                     // new baseline taken after
        Assert.Null(BiosSettings.BeforeUpdate([], "2.P3"));
        Assert.Null(BiosSettings.BeforeUpdate([old], null));
    }

    [Fact]
    public void SaveAndLoad_NewestFirst_Bounded()
    {
        for (var i = 0; i < 25; i++) BiosSettings.Save(Snap($"v{i}", time: DateTime.Now.AddMinutes(i)), _file);
        var all = BiosSettings.Load(_file);
        Assert.Equal(20, all.Count);
        Assert.Equal("v24", all[0].BiosVersion);
        Assert.Empty(BiosSettings.Load(_file + ".missing"));
    }

    [Fact]
    public void Describe_IsReadable()
    {
        Assert.Equal("RAM 3000 MT/s · işlemci ~4200 MHz · Secure Boot kapalı · TPM açık · sanallaştırma ?",
            BiosSettings.Describe(Snap("2.P3", sb: false, virt: null)));
    }

    [Fact, Trait("Category", "Live")]
    public void Capture_ReadsThisMachine()
    {
        var s = BiosSettings.Capture(null, "test");
        Assert.NotNull(s.RamSpeedMts);
        Assert.NotNull(s.CpuMhz);
    }
}
