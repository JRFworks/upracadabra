using Upracadabra.Core.Catalog;
using Upracadabra.Core.Store;

namespace Upracadabra.Platform.Windows.Store;

public sealed partial class StoreUpdateProvider
{
    private async Task<StoreCliOpinion> CrossCheckClipchampAsync(StoreInstalledIdentity identity, StoreCliOpinion family, CancellationToken token)
    {
        StoreCliOpinion product;
        try
        {
            var response = await runner.RunAsync(new(StoreCliOperation.Query, StoreCliProtocol.ClipchampId), token);
            product = StoreCliProtocol.ParseScoped(StoreCliProtocol.ClipchampId, identity.DisplayName, response,
                verifiedDesktop: false, verifiedClipchamp: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { product = new(StoreCheckOutcome.Failed, "Store product check failed."); }
        var result = product.Outcome == StoreCheckOutcome.UpdateAvailable ? product : family;
        return result with { Reason = $"Store family {family.Outcome}, product {StoreCliProtocol.ClipchampId} {product.Outcome}. {result.Reason}" };
    }

    private static async Task<PendingPackage[]?> ReadPendingAsync(Session current)
    {
        try
        {
            var help = await current.Runner.RunAsync(new(StoreCliOperation.PendingHelp), current.Token);
            if (!StoreCliProtocol.PendingSupported(help)) return null;
            current.Token.ThrowIfCancellationRequested();
            return StoreCliProtocol.ParsePending(await current.Runner.RunAsync(new(StoreCliOperation.Pending), current.Token));
        }
        catch (Exception) { return null; } // Optional comparison, independent of scoped answers.
    }

    public async Task<StoreListReview?> CompareAsync(IReadOnlyList<AppRow> rows, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Session current;
        lock (gate) current = session;
        if (current.Pending is not { IsValueCreated: true } pending) return null;
        var list = await pending.Value.WaitAsync(token);
        current.Token.ThrowIfCancellationRequested();
        if (list is null) return new(new(null, 0), []);
        var offers = new List<AppRow>();
        foreach (var entry in list)
        {
            token.ThrowIfCancellationRequested();
            // No fuzzy matches, unsigned packages, cached results or reliance on a name alone.
            var candidates = current.Signed.Where(x => Matches(entry, x.Value)).Take(2).ToArray();
            if (candidates.Length != 1) continue;
            var (fingerprint, identity) = candidates[0];
            var matches = rows.Where(r => r.Catalog.Store?.InstalledFingerprint == fingerprint).Take(2).ToArray();
            if (matches.Length != 1 || matches[0].IsStale) continue;
            var row = matches[0];
            if (row.Catalog.Store is not { IsCached: false, IdentityKind: StoreIdentityKind.MsixFamily } proof
                || proof.RegistrationIdentity != identity.RegistrationIdentity || proof.QueryIdentity != identity.QueryIdentity) continue;
            if (proof.FromPendingList)
            {
                // A coordinated scan already verified this positive. The final
                // registration pass covers it again just before publication.
                if (StorePreferencePolicy.GetOpinion(row, clock.GetUtcNow()) == StoreCheckOutcome.UpdateAvailable)
                    offers.Add(row);
                continue;
            }
            if (proof.Outcome == StoreCheckOutcome.Unknown) continue;
            try
            {
                if (!await identities.IsCurrentAsync(row.Installed, identity, token)) continue;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { continue; }
            var now = clock.GetUtcNow();
            var offer = proof with
            {
                Outcome = StoreCheckOutcome.UpdateAvailable, OfferedVersion = null, FromPendingList = true,
                Reason = "Store pending list matched the installed name, publisher and version. " + proof.Reason
            };
            var updated = AppStatusEvaluator.Evaluate(row.Installed, row.Catalog with { Store = offer }, now);
            if (StorePreferencePolicy.GetOpinion(updated, now) == StoreCheckOutcome.UpdateAvailable) offers.Add(updated);
        }
        token.ThrowIfCancellationRequested();
        current.Token.ThrowIfCancellationRequested();
        return new(new(list.Length, offers.Count), offers);
    }

    private static bool Matches(PendingPackage entry, StoreInstalledIdentity identity) =>
        entry.Name.Equals(identity.DisplayName, StringComparison.OrdinalIgnoreCase)
        && entry.InstalledVersion == identity.InstalledVersion
        && (entry.Publisher.Equals(identity.StorePublisher, StringComparison.OrdinalIgnoreCase)
            || StoreCliProtocol.IsClipchamp(identity) && entry.Publisher is "Microsoft Corp." or "Microsoft Corporation");
}
