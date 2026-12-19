using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Refresh;

namespace Upracadabra.Core.Inventory;

// An enumeration can omit a registry entry even when WinGet can locate it by
// its raw NSIS key. Only the exact local query may supply its channel and type.
public sealed class DesktopInventory(IInventoryReader inner, IInstalledCopyCatalog local) : IInventoryReader
{
    private readonly ProviderWorkLimiter work = new(1);
    public async Task<InventorySnapshot> ReadAsync(CancellationToken token)
    {
        var snapshot = await inner.ReadAsync(token);
        var matches = snapshot.Apps.Where(DesktopUpgrade.RegistryBitwarden).ToArray();
        if (!snapshot.Complete || matches.Length != 1) return snapshot;
        var app = matches[0];
        if (app.Channel is not null || app.InstallerType is not null ||
            snapshot.Apps.Count(x => string.Equals(app.ProductCode, x.ProductCode, StringComparison.OrdinalIgnoreCase)) != 1)
            return snapshot;
        InstalledCopySearch result;
        try
        {
            result = await work.InvokeAsync(ct => local.FindLocalAsync(app, ct), token,
                TimeSpan.FromSeconds(4), TimeProvider.System);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return snapshot; }
        token.ThrowIfCancellationRequested();
        if (result is not { Truncated: false, Matches: [var copy] }
            || copy.Scope != app.Scope || copy.Version != app.InstalledVersion || copy.Channel != ""
            || copy.InstallerType is not ("exe" or "nullsoft") || copy.PackageFamilyNames.Count != 0
            || !copy.PackageId.Equals(DesktopUpgrade.LocalId(app), StringComparison.OrdinalIgnoreCase)
            || !AppUpdateGuards.MatchesInstalledIdentifiers(DesktopUpgrade.NativeCode(app), null,
                copy.ProductCodes, copy.PackageFamilyNames)) return snapshot;
        var enriched = app with { Channel = copy.Channel, ObservedChannels = [copy.Channel],
            InstallerType = copy.InstallerType, Origins = [.. app.Origins, "WinGet local product lookup"] };
        return snapshot with { Apps = snapshot.Apps.Select(x => ReferenceEquals(x, app) ? enriched : x).ToArray() };
    }
}
