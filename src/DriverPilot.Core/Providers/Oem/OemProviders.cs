namespace DriverPilot.Core.Providers.Oem;

public static class OemProviders
{
    /// <summary>All OEM catalog providers; each one reports itself applicable only on its own vendor's machines.</summary>
    public static IReadOnlyList<IDriverProvider> All() => [new LenovoProvider(), new HpProvider(), new DellProvider()];
}
