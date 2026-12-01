namespace DriverPilot.Core.Providers.Vendors;

/// <summary>Component-vendor providers (GPU, chipset, network, motherboard BIOS) for OEM and self-built PCs.</summary>
public static class VendorProviders
{
    public static IReadOnlyList<IDriverProvider> All(NvidiaDriverBranch nvidiaBranch = NvidiaDriverBranch.GameReady) =>
    [
        new NvidiaProvider { Branch = nvidiaBranch },
        new AmdProvider(),
        new IntelProvider(),
        new MotherboardProvider(),
    ];
}
