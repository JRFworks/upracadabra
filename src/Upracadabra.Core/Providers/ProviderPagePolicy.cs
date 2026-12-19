using Upracadabra.Core.Catalog;
namespace Upracadabra.Core.Providers;
public static class ProviderPagePolicy
{
    public static OfficialPageAction? GetAction(AppRow row, DateTimeOffset now, Func<ReleaseObservation, bool>? permits = null)
    {
        if (row.IsStale || row.Catalog.IdentityConflict || row.Installed.ConflictingVersions || IndependentIdentityRules.Resolve(row.Installed).Ambiguous) return null;
        return row.Catalog.OfficialPageActions.FirstOrDefault(action => action.Binding.Binds(row.Installed)
            && OfficialPagePolicy.IsPageUri(action.Page) && row.Catalog.Observations.Any(observation => observation.Binding == action.Binding
                && observation.OfficialPage == action.Page && observation.CheckedAt == action.CheckedAt
                && ((observation.Relation != VersionRelation.Unknown || row.Catalog.InstalledCopyUnresolved && observation.Binding == row.Catalog.NativeBinding) && row.Catalog.Confidence == MatchConfidence.High || observation.Binding.IndependentIdentity)
                && observation.IsFresh(now) && (permits is null || permits(observation))));
    }
}
