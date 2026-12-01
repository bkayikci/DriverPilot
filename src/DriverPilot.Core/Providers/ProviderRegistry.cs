using DriverPilot.Core.Providers.Oem;
using DriverPilot.Core.Providers.Vendors;

namespace DriverPilot.Core.Providers;

public static class ProviderRegistry
{
    /// <summary>All providers in priority order. Each decides itself whether it applies to this machine.</summary>
    public static List<IDriverProvider> Default() =>
    [
        new WindowsUpdateProvider(),
        .. OemProviders.All(),
        .. VendorProviders.All(),
    ];
}
