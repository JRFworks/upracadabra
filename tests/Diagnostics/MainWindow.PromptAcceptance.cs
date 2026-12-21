using System.IO;
using Upracadabra.App.Updates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.App;

public partial class MainWindow
{
    // This window has an injected, inert backend. Present a real scanner
    // comparison against a synthetic Setup witness, without touching the registry.
    private async Task ShowFixtureReleaseAsync()
    {
        if (!IsHarness || handoffFixture is null && refinementOwn is null)
            throw new InvalidOperationException("A test release source is required.");
        var root = AppContext.BaseDirectory;
        var version = ownUpdates.CurrentVersion;
        var app = RegistryInventoryParser.Parse(new(OwnReleaseScanner.SetupKey, $"Upracadabra! {version} preview",
            version, "JRFworks", "machine", "64", false, root))!
            with { ProductCode = OwnReleaseScanner.SetupKey, InstallerType = "exe" };
        var now = DateTimeOffset.UtcNow;
        var comparison = new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null,
            VersionRelation.Unknown, now, "Fixture");
        var inventory = new AppSnapshot([new(app, comparison, AppStatus.Unmatched, false)], [], now, now, true);
        var scanner = new OwnReleaseScanner(ownUpdates, root, preview: true);
        viewModel.OwnScanner = scanner;
        var result = await scanner.CheckAsync(TimeProvider.System, default);
        viewModel.SetSnapshot(scanner.Attach(inventory, result));
        if (viewModel.OwnUpdateRow is null) throw new InvalidDataException("No matching fixture offer.");
    }
}
