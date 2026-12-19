namespace Upracadabra.Core.Catalog;
public static class ProductPagePolicy
{
    public static bool IsActionable(AppRow row,DateTimeOffset now)=>!row.IsStale && !AppStatusEvaluator.IsStale(row.Catalog,now)
        && row.Catalog.Confidence==MatchConfidence.High && row.Catalog.Outcome==CheckOutcome.Success
        && row.Catalog.Latest?.SourceId==ManifestResolver.PublicSourceId && OfficialPagePolicy.IsPageUri(row.Catalog.ProductPage);
    public static Uri? Sanitize(AppRow row,DateTimeOffset now)=>IsActionable(row,now)?row.Catalog.ProductPage:null;
}
public static class CatalogStatusPresentation
{
    public static bool CanSayUpToDate(AppRow row,DateTimeOffset now)=>!row.IsStale && !AppStatusEvaluator.IsStale(row.Catalog,now)
        && row.Catalog.Servicing is null && !row.Catalog.InstalledCopyUnresolved
        && row.Status==AppStatus.NoNewerCatalogVersion && row.Catalog.Outcome==CheckOutcome.Success && row.Catalog.Confidence==MatchConfidence.High
        && row.Catalog.CandidatesComparable && row.Catalog.Relation==VersionRelation.Equal && row.Catalog.Latest?.SourceId==ManifestResolver.PublicSourceId
        && !row.Installed.ConflictingVersions && !row.Installed.HasConflictingKnownChannels
        && !string.IsNullOrWhiteSpace(row.Installed.InstalledVersion)
        && !row.Installed.InstalledVersion.Equals("unknown",StringComparison.OrdinalIgnoreCase) && row.Installed.Channel==row.Catalog.Latest.Channel;
}
