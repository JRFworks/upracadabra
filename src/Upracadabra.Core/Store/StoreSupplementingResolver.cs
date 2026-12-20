using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;

namespace Upracadabra.Core.Store;
public sealed class StoreSupplementingResolver(ICatalogResolver inner, IStoreUpdateProvider store) : IProgressCatalogResolver, ICatalogRefreshLifecycle
{
    internal ICatalogResolver OtherSources => inner;
    internal IStoreInventoryScan? InventoryScan => store as IStoreInventoryScan;
    internal IStoreListReader? Pending => store as IStoreListReader;
    internal ICatalogResolver ForScan(Refresh.ScanOptions options)
    {
        var selected = !options.CheckPublishers && inner is ProviderCatalogResolver providers
            ? providers.WithoutPublishers : inner;
        return !options.CheckStore ? selected : ReferenceEquals(inner, selected) ? this : new StoreSupplementingResolver(selected, store);
    }
    public void BeginRefresh(CancellationToken token) { store.Reset(token); if (inner is ICatalogRefreshLifecycle lifecycle) lifecycle.BeginRefresh(token); }
    public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken token) => ResolveCoreAsync(app, true, null, token);
    public Task<CatalogResult> ResolveAfterSourceFailureAsync(InstalledApp app, CancellationToken token) => ResolveCoreAsync(app, false, null, token);
    public Task<CatalogResult> ResolveWithProgressAsync(InstalledApp app, bool nativeSourceAvailable, IProgress<CatalogResult> progress, CancellationToken token)
        => ResolveCoreAsync(app, nativeSourceAvailable, progress, token);
    private async Task<CatalogResult> ResolveCoreAsync(InstalledApp app, bool nativeAvailable, IProgress<CatalogResult>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); var gate = new object();
        var current = new CatalogResult(MatchConfidence.None, CheckOutcome.NotChecked, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, "Other source observations pending.");
        StoreAssessment? assessment = null;
        await Task.WhenAll(CheckStoreAsync(), CheckOtherAsync()); token.ThrowIfCancellationRequested();
        lock (gate) return current with { Store = assessment };
        void Publish() { token.ThrowIfCancellationRequested(); progress?.Report(current with { Store = assessment }); }
        async Task CheckStoreAsync()
        {
            StoreAssessment result;
            try { result = await store.CheckAsync(app, token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                result = new(StoreCheckOutcome.Failed, StorePreferencePolicy.RuleId, "unknown", Upracadabra.Core.AppUpdates.UpdatePlanningRequest.Fingerprint(app),
                    app.PackageFamilyName is null ? StoreIdentityKind.DesktopProduct : StoreIdentityKind.MsixFamily, app.PackageFamilyName ?? app.ProductCode ?? "", "",
                    app.InstalledVersion ?? "", app.Scope ?? "unknown", app.Architecture ?? "unknown", DateTimeOffset.UtcNow, $"Microsoft Store check failed (0x{error.HResult:X8}).");
            }
            lock (gate) { token.ThrowIfCancellationRequested(); assessment = result; Publish(); }
        }
        async Task CheckOtherAsync()
        {
            CatalogResult result;
            try
            {
                result = inner is IProgressCatalogResolver incremental
                    ? await incremental.ResolveWithProgressAsync(app, nativeAvailable, new InlineProgress(value => { lock (gate) { token.ThrowIfCancellationRequested(); current = value; Publish(); } }), token)
                    : !nativeAvailable && inner is ICatalogResolverWithSourceIsolation isolated ? await isolated.ResolveAfterSourceFailureAsync(app, token)
                    : nativeAvailable ? await inner.ResolveAsync(app, token)
                    : current with { Outcome = CheckOutcome.Failed, Evidence = "Public source check failed." };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) { lock (gate) result = current with { Outcome = CheckOutcome.Failed, Evidence = current.Evidence + $" Other source check failed (0x{error.HResult:X8})." }; }
            lock (gate) { token.ThrowIfCancellationRequested(); current = result; Publish(); }
        }
    }
    private sealed class InlineProgress(Action<CatalogResult> report) : IProgress<CatalogResult> { public void Report(CatalogResult value) => report(value); }
}
