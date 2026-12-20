using Upracadabra.Core.Catalog;

namespace Upracadabra.Core.Store;

public static class StoreScanValidation
{
    public static bool IsPackagedOffer(AppRow row) =>
        row.Catalog.Store is { IdentityKind: StoreIdentityKind.MsixFamily,
            Outcome: StoreCheckOutcome.UpdateAvailable, IsCached: false };

    public static AppSnapshot WithdrawOffers(AppSnapshot snapshot, DateTimeOffset now,
        IReadOnlySet<string>? changed = null)
    {
        int removed = 0;
        var rows = snapshot.Rows.Select(row =>
        {
            if (!IsPackagedOffer(row) || row.Catalog.Store is not { } proof ||
                changed is not null && !changed.Contains(proof.InstalledFingerprint)) return row;
            if (proof.FromPendingList) removed++;
            var unknown = proof with
            {
                Outcome = StoreCheckOutcome.Unknown, OfferedVersion = null, FromPendingList = false,
                Reason = "Windows could not confirm this installation again. Check for updates."
            };
            var result = AppStatusEvaluator.Evaluate(row.Installed, row.Catalog with { Store = unknown }, now);
            return changed is null ? result : result with { IsStale = true };
        }).ToArray();
        return snapshot with
        {
            Rows = rows, Complete = false,
            StoreList = snapshot.StoreList is { } list ? list with { Matched = Math.Max(0, list.Matched - removed) } : null,
            CoverageWarnings = [..snapshot.CoverageWarnings, "Some Store registrations changed or could not be confirmed. Check again."]
        };
    }
}
