using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Providers;

public sealed class ProviderCatalogResolver : IProgressCatalogResolver
{
    private readonly CatalogResolver nativeResolver;
    private readonly AppUpdates.IPythonSetupSource? python;
    private readonly IReadOnlyDictionary<string, IReleaseMetadataProvider> registered;
    private readonly MetadataMapping[] reviewed;
    private readonly TimeProvider clock;
    private readonly ProviderObservationWork metadataWork;
    private readonly ProviderObservationWork nativeWork = new(["identity", "native"]);
    private readonly TimeSpan budget;
    public ProviderCatalogResolver(IReadOnlyCatalog catalog, IEnumerable<IReleaseMetadataProvider> providers,
        IEnumerable<MetadataMapping> mappings, TimeProvider? timeProvider = null, TimeSpan? metadataBudget = null,
        AppUpdates.IPythonSetupSource? python = null)
    {
        this.python = python;
        nativeResolver = new(catalog);
        registered = providers.ToDictionary(provider => provider.ProviderId, StringComparer.Ordinal);
        reviewed = mappings.Take(17).ToArray();
        clock = timeProvider ?? TimeProvider.System; metadataWork = new(registered.Keys);
        budget = metadataBudget ?? TimeSpan.FromSeconds(12);
        if (reviewed.Length > 16 || budget <= TimeSpan.Zero || budget > TimeSpan.FromSeconds(15)) throw new ArgumentOutOfRangeException(nameof(metadataBudget));
    }
    public Task<CatalogResult> ResolveAsync(InstalledApp installed, CancellationToken token) => ResolveCoreAsync(installed, true, null, token);
    public Task<CatalogResult> ResolveAfterSourceFailureAsync(InstalledApp installed, CancellationToken token) => ResolveCoreAsync(installed, false, null, token);
    public Task<CatalogResult> ResolveWithProgressAsync(InstalledApp installed, bool nativeSourceAvailable, IProgress<CatalogResult> progress, CancellationToken token)
        => ResolveCoreAsync(installed, nativeSourceAvailable, progress, token);

    private async Task<CatalogResult> ResolveCoreAsync(InstalledApp app, bool sourceAvailable, IProgress<CatalogResult>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var proof = IndependentIdentityRules.Resolve(app);
        var currentNative = new CatalogResult(MatchConfidence.None, CheckOutcome.NotChecked, null, VersionRelation.Unknown,
            clock.GetUtcNow(), "Native identity observation pending.");
        var observations = new Dictionary<string, ReleaseObservation>(StringComparer.Ordinal);
        var gate = new object(); var conflict = proof.Ambiguous;
        var independent = proof.Proof is { } product ? reviewed.Where(x => x.NativePackageId == product.NativePackageId).ToArray() : [];
        if (proof.Proof is { } desktop && registered.ContainsKey(DesktopReleases.Id)
            && DesktopReleases.Mapping(desktop.NativePackageId) is { } feed)
            independent = [feed]; // One product-specific channel check, even if a generic native mapping exists.
        var independentTasks = independent.Select(mapping => CheckMetadataAsync(mapping, IndependentIdentityRules.Bind(app, proof.Proof!, mapping), proof.Proof!.Evidence)).ToArray();
        if (!conflict && proof.Proof is null && registered.ContainsKey(AdobeReleases.Id)
            && AdobeReleases.Mapping(app) is { } adobe)
        {
            var productProof = new IndependentProductProof(adobe.PackageId, "stable", true, "Adobe product registry evidence.");
            independentTasks = [CheckMetadataAsync(adobe, IndependentIdentityRules.Bind(app, productProof, adobe), productProof.Evidence)];
        }
        // Independent work is already running before COM identity or native release work starts.
        await Task.WhenAll(independentTasks.Append(CheckNativeAsync()));
        token.ThrowIfCancellationRequested();
        CatalogResult result;
        lock (gate) result = Compose(app, currentNative, observations.Values.ToArray(), clock.GetUtcNow(), conflict);
        if (sourceAvailable && python is not null
            && AppUpdates.PythonSetupPolicy.Candidate(app, result, clock.GetUtcNow()) is { } version)
        {
            try
            {
                var setup = await metadataWork.InvokeAsync(WindowsPublisherReleases.Id,
                    ct => python.CheckAsync(app, version, ct), token, budget, clock);
                var candidate = result with { PythonSetup = setup };
                if (AppUpdates.PythonSetupPolicy.Binds(app, candidate, clock.GetUtcNow())) return candidate;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { /* Keep the publisher page when local proof or corroboration is unavailable. */ }
        }
        token.ThrowIfCancellationRequested();
        return result;

        void Publish()
        {
            token.ThrowIfCancellationRequested();
            progress?.Report(Compose(app, currentNative, observations.Values.ToArray(), clock.GetUtcNow(), conflict));
        }
        async Task CheckNativeAsync()
        {
            CatalogResult identity;
            try { identity = await nativeWork.InvokeAsync("identity", ct => nativeResolver.CorrelateAsync(app, ct), token, budget, clock); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) { identity = new(MatchConfidence.None, CheckOutcome.Failed, null, VersionRelation.Unknown,
                clock.GetUtcNow(), $"Native identity check failed or exceeded its budget (0x{error.HResult:X8})."); }
            var binding = identity.NativeBinding;
            lock (gate)
            {
                currentNative = identity;
                if (identity.Outcome == CheckOutcome.Ambiguous && independent.Any(m => m.ProviderId == DesktopReleases.Id))
                    conflict = true;
                conflict |= binding is not null && IndependentIdentityRules.ConflictsWithNative(app, binding.PackageId);
                if (binding is not null) currentNative = identity with { Outcome = CheckOutcome.Failed,
                    Evidence = sourceAvailable ? "Exact identity proven; native metadata observation pending." : "Public source refresh failed; native target unavailable." };
                Publish();
            }
            // These fallback feeds observe only unbound products. Never redirect a
            // native update, or interpret an ambiguous native match as a new one.
            if (binding is null && !conflict && proof.Proof is null && identity.Outcome == CheckOutcome.Unmatched
                && registered.ContainsKey(WindowsPublisherReleases.Id)
                && WindowsPublisherReleases.Mapping(app) is { } feedMapping)
            {
                var feedProof = new IndependentProductProof(feedMapping.NativePackageId, feedMapping.NativeChannel, true,
                    "Publisher, product and release line matched.");
                await CheckMetadataAsync(feedMapping, IndependentIdentityRules.Bind(app, feedProof, feedMapping), feedProof.Evidence);
            }
            if (binding is null || !binding.Binds(app) || conflict) return;
            // A reviewed independent rule owns its product's channel semantics, including unresolved stable/Beta.
            var mappedTasks = proof.Proof is null ? reviewed.Where(x => x.NativeSourceId == binding.SourceId && x.NativePackageId == binding.PackageId && x.NativeChannel == binding.Channel)
                .Select(mapping => CheckMetadataAsync(mapping, binding with { ProviderId = mapping.ProviderId, SourceId = mapping.SourceId, PackageId = mapping.PackageId }, "Exact native product mapping.")).ToArray() : [];
            await Task.WhenAll(mappedTasks.Append(ObserveNativeAsync(binding, identity.InstalledCopy)));
        }
        async Task ObserveNativeAsync(ProviderBinding binding, InstalledCopyAssessment? exactCopy)
        {
            CatalogResult result; CatalogResult? retainedMetadata = null;
            if (!sourceAvailable) { lock (gate) { observations["native"] = NativeObservation(currentNative); Publish(); } return; }
            try
            {
                result = await nativeWork.InvokeAsync("native", ct => nativeResolver.ObserveNativeAsync(app, binding, ct, metadata =>
                {
                    lock (gate)
                    {
                        ct.ThrowIfCancellationRequested(); retainedMetadata = metadata; currentNative = metadata;
                        observations["native"] = NativeObservation(metadata); Publish();
                    }
                }, exactCopy), token, budget, clock);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                lock (gate)
                {
                    if (retainedMetadata?.InstalledCopy is { } pending)
                    {
                        var reason = $"Installed-copy targeting check failed or exceeded its budget (0x{error.HResult:X8}). Select Check now to try again.";
                        result = retainedMetadata with { InstalledCopy = pending with { State = InstalledCopyState.Failed, Reason = reason },
                            Link = retainedMetadata.Link with { Reason = reason }, Evidence = retainedMetadata.Evidence + "\nTarget assessment: Failed. " + reason };
                    }
                    else result = currentNative with { Outcome = CheckOutcome.Failed, Latest = null, Relation = VersionRelation.Unknown,
                        Evidence = $"Exact identity retained; native metadata failed or exceeded its budget (0x{error.HResult:X8})." };
                }
            }
            lock (gate) { token.ThrowIfCancellationRequested(); currentNative = result; observations["native"] = NativeObservation(result); Publish(); }
        }
        ReleaseObservation NativeObservation(CatalogResult native) => new(native.NativeBinding!, native.Latest?.Version,
            app.ConflictingVersions ? VersionRelation.Unknown : native.Relation,
            native.Outcome == CheckOutcome.Success ? AppStatusEvaluator.IsStale(native, clock.GetUtcNow()) ? ObservationState.Stale : ObservationState.Fresh : ObservationState.Failed,
            native.CheckedAt, null, null, OfficialPagePolicy.IsPageUri(native.Link.Uri) ? native.Link.Uri : null, native.Evidence);
        async Task CheckMetadataAsync(MetadataMapping mapping, ProviderBinding mapped, string identityEvidence)
        {
            var key = mapping.ProviderId + "|" + mapping.SourceId + "|" + mapping.PackageId;
            lock (gate) { observations[key] = FailedObservation(mapped, "Independent metadata observation pending."); Publish(); }
            ReleaseObservation observation;
            try
            {
                if (!registered.TryGetValue(mapping.ProviderId, out var provider)) throw new InvalidOperationException("Metadata provider is not registered.");
                observation = await metadataWork.InvokeAsync(mapping.ProviderId, ct => provider.ObserveAsync(mapped, app.InstalledVersion, ct), token, budget, clock);
                var python = mapping is { ProviderId: WindowsPublisherReleases.Id, PackageId: WindowsPublisherReleases.Python };
                var expectedPage = python ? WindowsPublisherReleases.PythonReleasePage(observation.Version, mapping.NativeChannel) : mapping.OfficialPage;
                if (observation.Binding != mapped || observation.OfficialPage is { } page && (page != expectedPage || !OfficialPagePolicy.IsPageUri(page)))
                    throw new InvalidOperationException("Metadata provider changed its binding or reviewed official page.");
                observation = observation with { Relation = app.ConflictingVersions || (mapped.IndependentIdentity ? !mapped.ComparisonSupported : app.Channel is null)
                    || mapping.ProviderId == DesktopReleases.Id && !DesktopReleases.Comparable(mapping.PackageId, observation.Version, app.InstalledVersion)
                    ? VersionRelation.Unknown : NumericReleaseVersion.Compare(observation.Version,
                        python ? WindowsPublisherReleases.PythonVersion(app.Name, app.InstalledVersion)
                            : mapping.ProviderId == WindowsPublisherReleases.Id
                                ? WindowsPublisherReleases.ListingVersion(mapping.PackageId, app.InstalledVersion) : app.InstalledVersion,
                        mapping.PackageId == "firefox-esr"),
                    Evidence = identityEvidence + " " + observation.Evidence };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) { observation = FailedObservation(mapped, $"Independent metadata failed or exceeded its budget (0x{error.HResult:X8})."); }
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                // A valid Adobe page can omit a supported prior major entirely.
                // In that case leave native evidence and the Creative Cloud action alone.
                observations[key] = observation;
                Publish();
            }
        }
    }
    private ReleaseObservation FailedObservation(ProviderBinding binding, string evidence)
        => new(binding, null, VersionRelation.Unknown, ObservationState.Failed, clock.GetUtcNow(), null, null, null, evidence);
    private static CatalogResult Compose(InstalledApp app, CatalogResult native, IReadOnlyList<ReleaseObservation> observations, DateTimeOffset now, bool conflict)
    {
        // A failed optional feed must not make a freshly observed registry entry
        // stale and thereby remove it from the next approved desktop Store lookup.
        if (native.Outcome == CheckOutcome.Unmatched && observations is [{ Binding.ProviderId: DesktopReleases.Id or AdobeReleases.Id or WindowsPublisherReleases.Id,
                Version: null } unavailable])
        {
            native = native with { Evidence = native.Evidence + " Publisher check unavailable. " + unavailable.Evidence };
            observations = [];
        }
        var snapshot = observations.ToArray(); ReleaseObservation? display = null;
        if (!conflict)
        {
            // Ordering known release numbers is separate from comparing a release to this installation.
            foreach (var observation in snapshot.Where(x => x.Binding.Binds(app) && x.IsFresh(now)
                && (x.Relation != VersionRelation.Unknown || x.Binding.IndependentIdentity) && x.Version is not null))
            {
                if (display is null) { display = observation; continue; }
                var relation = NumericReleaseVersion.Compare(observation.Version, display.Version, observation.Binding.PackageId == "firefox-esr" || native.NativeBinding?.PackageId == "Mozilla.Firefox.ESR");
                if (relation == VersionRelation.Unknown) { display = null; break; }
                if (relation == VersionRelation.Greater) display = observation;
            }
            display ??= snapshot.FirstOrDefault(x => x.Binding.IndependentIdentity && x.Binding.Binds(app) && x.IsFresh(now) && x.Version is not null);
        }
        return native with { VendorTarget = Upracadabra.Core.AppUpdates.FirefoxVendorPolicy.Select(app, native, snapshot, now), Observations = snapshot, DisplayLatest = display, IdentityConflict = conflict,
            OfficialPageActions = conflict || app.ConflictingVersions ? [] : snapshot.Where(x => x.Binding.Binds(app) && x.IsFresh(now)
                && (x.Relation != VersionRelation.Unknown || x.Binding.IndependentIdentity || native.InstalledCopyUnresolved && x.Binding == native.NativeBinding) && x.Version is not null && OfficialPagePolicy.IsPageUri(x.OfficialPage))
                .Select(x => new OfficialPageAction(x.Binding, x.OfficialPage!, x.CheckedAt, x.Evidence)).ToArray() };

    }
}
