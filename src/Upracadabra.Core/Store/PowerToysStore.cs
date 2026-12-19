using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Store;

public static class PowerToysStore
{
    public const string Sku = "XP89DCGQ3K6VLD";
    public const string StoreName = "Microsoft PowerToys";

    public static bool IsSupported(InstalledApp app) =>
        app is { Name: "PowerToys (Preview) x64" or "PowerToys (Preview) ARM64" or "Microsoft PowerToys" or "PowerToys",
            Publisher: "Microsoft Corporation", Architecture: null or "x64" or "arm64", InstanceCorrelation: null }
        && DesktopStorePolicy.IsEligible(app)
        && Version.TryParse(app.InstalledVersion, out var version) && version.Revision >= 0
        && version.ToString() == app.InstalledVersion && app.ObservedVersions.All(v => v == app.InstalledVersion);
}
