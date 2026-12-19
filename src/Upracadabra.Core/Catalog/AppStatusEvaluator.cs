using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Catalog;

public static class AppStatusEvaluator
{
    public static AppRow Evaluate(InstalledApp installed, CatalogResult result, DateTimeOffset now)
    {
        if (result.Servicing is not null && VCRuntimeServicingPolicy.ComparisonVersion(installed, result.Latest, result.Servicing, now) is null)
            result = result with { Relation = VersionRelation.Unknown, CandidatesComparable = false, Outcome = CheckOutcome.NotChecked,
                Observations = result.Observations.Select(x => x.Binding.ProviderId == "winget"
                    ? x with { Relation = VersionRelation.Unknown, State = Providers.ObservationState.Stale } : x).ToArray(),
                DisplayLatest = result.DisplayLatest?.Binding.ProviderId == "winget" ? null : result.DisplayLatest,
                OfficialPageActions = result.OfficialPageActions.Where(x => x.Binding.ProviderId != "winget").ToArray() };
        // Row display freshness can use a successful independent observation. Native
        // action eligibility still calls IsStale below for the native target itself.
        var bound = result.Observations.Where(x => x.Binding.Binds(installed)).ToArray();
        var stale = result.Observations.Count > 0 ? !bound.Any(x => x.IsFresh(now))
            : result.NativeBinding is { } binding && !binding.Binds(installed) || IsStale(result, now);
        var status = result.Outcome switch {
            CheckOutcome.Failed => AppStatus.CheckFailed, CheckOutcome.NotChecked => AppStatus.NotChecked,
            CheckOutcome.Unmatched => AppStatus.Unmatched, CheckOutcome.Ambiguous => AppStatus.Ambiguous,
            _ => EvaluateKnown(installed, result) };
        if (result.Observations.Count > 0)
        {
            var fresh = bound.Where(x => x.IsFresh(now)).ToArray();
            // An exact GUID can identify a WinGet package without establishing a
            // channel. Its empty version adds no comparison to a verified publisher result.
            if (result.Latest is null && fresh.Any(x => x.Binding.ProviderId == Providers.DesktopReleases.Id
                && x.Binding.IndependentIdentity && x.Binding.ComparisonSupported && x.Version is not null
                && x.Relation != VersionRelation.Unknown))
                fresh = fresh.Where(x => !(x.Binding.ProviderId == "winget" && x.Binding == result.NativeBinding
                    && x.Version is null && x.Relation == VersionRelation.Unknown)).ToArray();
            if (installed.ConflictingVersions || string.IsNullOrWhiteSpace(installed.InstalledVersion))
                status = AppStatus.UnknownVersion;
            else if (fresh.Any(x => x.Relation == VersionRelation.Greater)) status = AppStatus.UpdateAvailable;
            else if (fresh.Any(x => x.Binding.IndependentIdentity && x.Relation == VersionRelation.Unknown)) status = AppStatus.UnknownVersion;
            else if (installed.Channel is null && !fresh.Any(x => x.Binding.IndependentIdentity && x.Binding.ComparisonSupported)) status = AppStatus.UnknownVersion;
            else if (bound.Any(x => x.State is Providers.ObservationState.Failed or Providers.ObservationState.RateLimited)) status = AppStatus.CheckFailed;
            else if (bound.Any(x => !x.IsFresh(now))) status = AppStatus.NotChecked;
            else if (fresh.Length == 0) status = AppStatus.NotChecked;
            else if (fresh.Any(x => x.Relation == VersionRelation.Unknown)) status = AppStatus.UnknownVersion;
            else status = fresh.Any(x => x.Relation == VersionRelation.Equal) ? AppStatus.NoNewerCatalogVersion : AppStatus.InstalledNewer;
        }
        else if (result.NativeBinding is { } native && !native.Binds(installed)) status = AppStatus.NotChecked;
        if (result.VendorTarget?.Binds(installed, now) == true) { status = AppStatus.UpdateAvailable; stale = false; }
        if (result.IdentityConflict) status = AppStatus.Ambiguous;
        if (installed.HasConflictingKnownChannels && status is AppStatus.UpdateAvailable or AppStatus.NoNewerCatalogVersion or AppStatus.InstalledNewer)
            status = AppStatus.UnknownVersion;
        if (stale && status is AppStatus.NoNewerCatalogVersion or AppStatus.InstalledNewer) status = AppStatus.NotChecked;
        if (status is AppStatus.Unmatched or AppStatus.Ambiguous or AppStatus.UnknownVersion or AppStatus.CheckFailed or AppStatus.NotChecked)
            result = result with { Link = new(DownloadKind.Unavailable, null, "Identity/version check is unresolved.") };
        var store = Upracadabra.Core.Store.StorePreferencePolicy.GetOpinion(installed, result, now);
        if (store is Upracadabra.Core.Store.StoreCheckOutcome.Current or Upracadabra.Core.Store.StoreCheckOutcome.UpdateAvailable)
        {
            status = store == Upracadabra.Core.Store.StoreCheckOutcome.Current ? AppStatus.NoNewerCatalogVersion : AppStatus.UpdateAvailable;
            stale = false;
        }
        else if (status == AppStatus.UpdateAvailable && result.RuntimeDownload is not null
            && !AppUpdates.AppUpdateEligibility.CanReview(new(installed, result, status, stale), now))
        {
            // Preserve the WinGet reference without advertising an unavailable manual download.
            status = VCRuntimeServicingPolicy.CompareDownload(installed, result, now) switch {
                VersionRelation.Greater => AppStatus.UpdateAvailable,
                VersionRelation.Equal or VersionRelation.Less => AppStatus.NoNewerDownload,
                _ => AppStatus.UnknownVersion };
        }
        return new(installed, result, status, stale);
    }

    public static bool IsStale(CatalogResult result, DateTimeOffset now) =>
        result.Outcome is CheckOutcome.Failed or CheckOutcome.NotChecked || result.CheckedAt > now.AddMinutes(1) || now - result.CheckedAt > TimeSpan.FromHours(24) ||
        result.Latest?.SourceUpdatedAt is { } updated && (updated > now.AddMinutes(1) || now - updated > TimeSpan.FromHours(24));

    private static AppStatus EvaluateKnown(InstalledApp installed, CatalogResult result)
    {
        if (result.Confidence != MatchConfidence.High) return result.Confidence == MatchConfidence.Ambiguous ? AppStatus.Ambiguous : AppStatus.Unmatched;
        if (installed.ConflictingVersions || string.IsNullOrWhiteSpace(installed.InstalledVersion) ||
            installed.InstalledVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase) || installed.Channel is null ||
            result.Latest is null || installed.Channel != result.Latest.Channel || !result.CandidatesComparable) return AppStatus.UnknownVersion;
        return result.Relation switch { VersionRelation.Greater => AppStatus.UpdateAvailable, VersionRelation.Equal => AppStatus.NoNewerCatalogVersion,
            VersionRelation.Less => AppStatus.InstalledNewer, _ => AppStatus.UnknownVersion };
    }
}

public static class VersionSelection
{
    public static ReleaseMetadata? Greatest(IReadOnlyList<ReleaseMetadata> candidates, string? channel,
        Func<ReleaseMetadata, string, VersionRelation> compare)
    {
        if (channel is null) return null;
        var relevant = candidates.Where(x => x.Channel == channel).ToList();
        if (relevant.Count == 0 || relevant.Any(x => x.SourceId != relevant[0].SourceId || x.PackageId != relevant[0].PackageId)) return null;
        ReleaseMetadata? greatest = null;
        foreach (var candidate in relevant)
        {
            if (compare(candidate, candidate.Version) != VersionRelation.Equal) return null;
            if (greatest is null) { greatest = candidate; continue; }
            var relation = compare(candidate, greatest.Version);
            if (relation == VersionRelation.Unknown || compare(greatest, candidate.Version) != Reverse(relation)) return null;
            if (relation == VersionRelation.Greater) greatest = candidate;
        }
        if (greatest is not null && relevant.Any(candidate => compare(greatest, candidate.Version) is not (VersionRelation.Greater or VersionRelation.Equal)
            || compare(candidate, greatest.Version) != Reverse(compare(greatest, candidate.Version)))) return null;
        return greatest;
    }
    private static VersionRelation Reverse(VersionRelation relation) => relation switch {
        VersionRelation.Greater => VersionRelation.Less, VersionRelation.Less => VersionRelation.Greater,
        VersionRelation.Equal => VersionRelation.Equal, _ => VersionRelation.Unknown };
}
