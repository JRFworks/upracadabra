using Upracadabra.Core.Catalog;
namespace Upracadabra.Core.AppUpdates;
public sealed class BatchUpdateCoordinator(IAppUpdateBackend backend, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private int busy; private BatchUpdatePreparation? issued; private string? issuedFingerprint;
    public bool IsBusy => Volatile.Read(ref busy) != 0;
    public AppUpdateProgress ActiveProgress { get; private set; } = new(AppUpdatePhase.Finished);
    public async Task<BatchUpdatePreparation> PrepareAsync(IReadOnlyList<AppRow> rows, CancellationToken ct, IProgress<BatchUpdateProgress>? preparationProgress = null)
    {
        Enter(); issued = null; issuedFingerprint = null;
        try
        {
            var snapshot = OrderForConfirmation(rows).Select(FreezeRow).ToArray(); var items = new List<BatchReviewItem>();
            if (snapshot.Select(Key).Distinct(StringComparer.Ordinal).Count() != snapshot.Length)
                throw new InvalidOperationException("Duplicate installation identities require a fresh inventory.");
            for (var index = 0; index < snapshot.Length; index++)
            {
                var row = snapshot[index];
                preparationProgress?.Report(new(index + 1, snapshot.Length, row, new(AppUpdatePhase.Preparing)));
                if (ct.IsCancellationRequested) { items.Add(new(row, null, "Preparation cancelled; no installer started.") { PreparationCancelled = true }); continue; }
                if (!AppUpdateEligibility.CanBatch(row, clock.GetUtcNow())) { items.Add(new(row, null, BlockedReason(row))); continue; }
                ActiveProgress = new(AppUpdatePhase.Preparing);
                try { items.Add(new(row, Freeze(await backend.PrepareAsync(row, null, ct)), null)); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { items.Add(new(row, null, "Preparation cancelled; no installer started.") { PreparationCancelled = true }); }
                catch (Exception error)
                {
                    var failure = AppUpdatePreparationFailure.FromException(error);
                    items.Add(new(row, null, failure.Message) { PreparationFailure = failure });
                }
            }
            return Issue(items, ct.IsCancellationRequested);
        }
        finally { Finish(); }
    }
    public async Task<BatchUpdatePreparation> AcceptSourcesAsync(BatchUpdatePreparation preparation, IReadOnlyDictionary<string, string> exactConsents, CancellationToken ct, IProgress<BatchUpdateProgress>? preparationProgress = null)
    {
        Enter();
        try
        {
            Validate(preparation);
            var consents = new Dictionary<string, string>(exactConsents, StringComparer.Ordinal);
            var required = preparation.Items.Where(x => x.Review?.SourceConsentRequired == true).ToArray();
            if (required.Length == 0 || consents.Count != required.Length || required.Any(x => !consents.TryGetValue(x.Key, out var digest) || digest != x.Review!.Fingerprint))
                throw new InvalidOperationException("Each exact displayed source review must be accepted.");
            Consume(); var items = new List<BatchReviewItem>();
            for (var index = 0; index < preparation.Items.Count; index++)
            {
                var item = preparation.Items[index];
                if (item.Review?.SourceConsentRequired != true) { items.Add(item); continue; }
                preparationProgress?.Report(new(index + 1, preparation.DetectedCount, item.Row, new(AppUpdatePhase.Preparing)));
                if (ct.IsCancellationRequested) { items.Add(item with { Review = null, BlockedReason = "Source review cancelled; no installer started.", PreparationCancelled = true }); continue; }
                try
                {
                    var review = await backend.PrepareAsync(item.Row, item.Review.SourceAgreements, ct);
                    items.Add(review.SourceConsentRequired
                        ? item with { Review = null, BlockedReason = "Source terms still require review." }
                        : item with { Review = Freeze(review), BlockedReason = null, PreparationFailure = null });
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                { items.Add(item with { Review = null, BlockedReason = "Source review cancelled; no installer started.", PreparationCancelled = true }); }
                catch (Exception error)
                {
                    var failure = AppUpdatePreparationFailure.FromException(error);
                    items.Add(item with { Review = null, BlockedReason = failure.Message, PreparationFailure = failure });
                }
            }
            return Issue(items, ct.IsCancellationRequested);
        }
        finally { Finish(); }
    }
    // Legacy callers displayed and explicitly accepted package terms alongside their
    // exact per-item fingerprints. New presentation must use the full queue receipt.
    public Task<BatchUpdateResult> ConfirmAsync(BatchUpdatePreparation preparation, IReadOnlyDictionary<string, string> exactConsents,
        IProgress<BatchUpdateProgress> progress, CancellationToken ct)
    {
        if (preparation.NeedsSourceConsent) throw new InvalidOperationException("Source terms require an exact separate review.");
        return ConfirmAsync(preparation, new(preparation.Fingerprint, exactConsents), progress, ct,
            (legal, _) => Task.FromResult<BatchLegalAcceptance?>(new(legal.QueueFingerprint, legal.ItemKey, legal.ReviewFingerprint)));
    }
    public async Task<BatchUpdateResult> ConfirmAsync(BatchUpdatePreparation preparation, BatchQueueConfirmation confirmation,
        IProgress<BatchUpdateProgress> progress, CancellationToken ct,
        Func<BatchLegalReview, CancellationToken, Task<BatchLegalAcceptance?>>? acceptLegal = null,
        IReadOnlyDictionary<string,DisplayedEffectsConsent>? effectsConsents = null)
    {
        Enter();
        try
        {
            Validate(preparation);
            var exact = new Dictionary<string, string>(confirmation.ExactPreparedReviews, StringComparer.Ordinal);
            var bound = preparation.Items.Where(x => x.Review is { SourceConsentRequired: false }).ToArray();
            if (confirmation.QueueFingerprint != issuedFingerprint || exact.Count != bound.Length
                || bound.Any(x => !exact.TryGetValue(x.Key, out var digest) || digest != x.Review!.Fingerprint))
                throw new InvalidOperationException("The complete queue and its exact prepared targets require confirmation.");
            Consume();
            // Every effects-bearing member needs the exact displayed consent before any helper authority.
            var authorized = new Dictionary<string,AppUpdateReview>(StringComparer.Ordinal);
            var effectsFailures = new Dictionary<string,string>(StringComparer.Ordinal);
            var confirmationId=Guid.NewGuid();
            var grants = bound.Where(x=>MaterialEffectsPolicy.Required(x.Review!)).ToDictionary(x=>x.Key,x=>
                MaterialEffectsPolicy.Grant(x.Review!,effectsConsents is not null && effectsConsents.TryGetValue(x.Key,out var consent)?consent:null,confirmationId,preparation.Fingerprint));
            foreach(var item in bound.Where(x=>MaterialEffectsPolicy.Required(x.Review!)))
            {
                try
                {
                    var grant=grants[item.Key];
                    var fresh=await backend.PrepareAsync(item.Review!.Row,item.Review.SourceAgreements,ct);
                    if(fresh.Fingerprint!=item.Review.Fingerprint)throw new InvalidOperationException("Material effects or update facts changed. Review again.");
                    authorized.Add(item.Key,backend is IMaterialEffectsGrantIssuer issuer?issuer.AuthorizeEffects(fresh,grant):throw new InvalidOperationException("Material-effects authorization is unavailable."));
                }
                catch(Exception error) { effectsFailures[item.Key]=error is OperationCanceledException?"Review canceled; no installer started.":error.Message; }
            }
            var executable=bound.Where(x=>!MaterialEffectsPolicy.Required(x.Review!)||authorized.ContainsKey(x.Key)).Select(x=>authorized.GetValueOrDefault(x.Key)??x.Review!).ToArray();
            await using var batchScope=executable.Length>0?(backend as IConfirmedUpdateBatchBackend)?.BeginConfirmedBatch(executable)??EmptyUpdateBatchScope.Instance:EmptyUpdateBatchScope.Instance;
            var outcomes = new List<BatchItemOutcome>(); var attempted = 0; var stopRequested=false;
            for (var index = 0; index < preparation.Items.Count; index++)
            {
                var item = preparation.Items[index]; var position = index + 1;
                ActiveProgress = new(AppUpdatePhase.Preparing);
                progress.Report(new(position, preparation.DetectedCount, item.Row, ActiveProgress));
                if (ct.IsCancellationRequested||stopRequested) { var cancelled=new AppUpdateResult(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};outcomes.Add(new(item.Row,BatchItemDisposition.Cancelled,cancelled.Message,cancelled));continue; }
                if (!AppUpdateEligibility.CanBatch(item.Row, clock.GetUtcNow()))
                { outcomes.Add(new(item.Row, BatchItemDisposition.Blocked, BlockedReason(item.Row))); continue; }
                if(effectsFailures.TryGetValue(item.Key,out var effectsFailure))
                { outcomes.Add(new(item.Row,BatchItemDisposition.NeedsReview,effectsFailure));continue; }
                var invoked=false;
                try
                {
                    // Revisit every eligible original row, including an earlier failure.
                    // A new successful preparation is evidence, never new installer consent.
                    var acceptedSources = item.Review is { SourceConsentRequired: false } ? item.Review.SourceAgreements : null;
                    var fresh = authorized.GetValueOrDefault(item.Key) ?? await backend.PrepareAsync(item.Review is { SourceConsentRequired: false } ? item.Review.Row : item.Row, acceptedSources, ct);
                    if (fresh.SourceConsentRequired)
                    {
                        if (item.Review is not { SourceConsentRequired: true } || fresh.Fingerprint != item.Review.Fingerprint)
                        { outcomes.Add(new(item.Row, BatchItemDisposition.NeedsReview, "Source terms changed. Review this app again.")); continue; }
                        if (!await AcceptLegalAsync(fresh, true))
                        { outcomes.Add(new(item.Row, BatchItemDisposition.Blocked, "Source terms were not accepted.")); continue; }
                        fresh = await backend.PrepareAsync(item.Row, fresh.SourceAgreements, ct);
                    }
                    if (item.Review is not { SourceConsentRequired: false } || fresh.SourceConsentRequired || fresh.CanonicalFingerprint != item.Review.CanonicalFingerprint)
                    { outcomes.Add(new(item.Row, BatchItemDisposition.NeedsReview, "A safe target was found or changed after confirmation. Review this app again.")); continue; }
                    if (fresh.PackageAgreements.Count > 0 && !await AcceptLegalAsync(fresh, false))
                    { outcomes.Add(new(item.Row, BatchItemDisposition.Blocked, "Package terms were not accepted.")); continue; }
                    ct.ThrowIfCancellationRequested(); attempted++;invoked=true;
                    // Pass the actual fresh router-issued object, never a copied receipt.
                    var result = await backend.ApplyAsync(fresh, new Forward(value =>
                    { ActiveProgress = value; progress.Report(new(position, preparation.DetectedCount, item.Row, value)); }), ct);
                    var disposition = BatchItemOutcome.Classify(result);
                    outcomes.Add(new(item.Row, disposition, result.Message, result){ConfirmedRow=fresh.Row});
                    stopRequested|=result.BatchStopRequested;

                    async Task<bool> AcceptLegalAsync(AppUpdateReview review, bool sourceOnly)
                    {
                        if (acceptLegal is null) return false;
                        var displayedFingerprint=review.MaterialConsent is null?review.Fingerprint:review.CanonicalFingerprint;
                        var legal = new BatchLegalReview(preparation.Fingerprint, item.Key, displayedFingerprint,
                            sourceOnly ? [] : Array.AsReadOnly(review.PackageAgreements.ToArray()))
                        { SourceAgreements = sourceOnly ? Array.AsReadOnly(review.SourceAgreements.ToArray()) : [] };
                        var receipt = await acceptLegal(legal, ct);
                        ct.ThrowIfCancellationRequested();
                        return receipt is not null && receipt.QueueFingerprint == legal.QueueFingerprint
                            && receipt.ItemKey == legal.ItemKey && receipt.ReviewFingerprint == legal.ReviewFingerprint
                            && displayedFingerprint == legal.ReviewFingerprint;
                    }
                }
                catch (OperationCanceledException)
                { var cancelled=new AppUpdateResult(false,invoked?"The operation completion could not be confirmed after cancellation.":"Update canceled. No installer started.","Cancelled"){CompletionEvidence=invoked?UpdateCompletionEvidence.Unknown:UpdateCompletionEvidence.NoMutation,ReconciliationRequired=invoked};outcomes.Add(new(item.Row,BatchItemOutcome.Classify(cancelled),cancelled.Message,cancelled)); }
                catch (Exception error)
                {
                    var failure = AppUpdatePreparationFailure.FromException(error);
                    var disposition = error is InvalidOperationException
                        ? item.Review is null || error is AppUpdatePreparationException ? BatchItemDisposition.Blocked : BatchItemDisposition.NeedsReview
                        : BatchItemDisposition.Failed;
                    outcomes.Add(new(item.Row, disposition, failure.Message, PreparationFailure: failure));
                }
            }
            return new(Array.AsReadOnly(outcomes.ToArray()), attempted, ct.IsCancellationRequested||stopRequested);
        }
        finally { Finish(); }
    }
    public static IReadOnlyList<AppRow> OrderForConfirmation(IEnumerable<AppRow> rows)=>rows.OrderBy(row=>UpdaterDependencyPolicy.IsDependency(row.Installed,row.Catalog.Latest?.SourceId,row.Catalog.Latest?.PackageId)?1:0).ToArray();
    private BatchUpdatePreparation Issue(IEnumerable<BatchReviewItem> items, bool cancelled)
    { issued = new(Array.AsReadOnly(items.ToArray()), clock.GetUtcNow(), cancelled); issuedFingerprint = issued.Fingerprint; return issued; }
    private void Validate(BatchUpdatePreparation preparation)
    {
        if (issued is null || !ReferenceEquals(issued, preparation) || issuedFingerprint != preparation.Fingerprint || preparation.Cancelled
            || clock.GetUtcNow() < issued.CreatedAt || clock.GetUtcNow() - issued.CreatedAt > TimeSpan.FromMinutes(5))
            throw new InvalidOperationException("This batch review is no longer valid. Prepare a fresh review.");
    }
    private void Consume() { issued = null; issuedFingerprint = null; }
    private void Enter() { if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) throw new InvalidOperationException("Another queue operation is still active."); }
    private void Finish() { ActiveProgress = new(AppUpdatePhase.Finished); Volatile.Write(ref busy, 0); }
    private static AppUpdateReview Freeze(AppUpdateReview review) => review with
    { Row = FreezeRow(review.Row), SourceAgreements = Array.AsReadOnly(review.SourceAgreements.ToArray()), PackageAgreements = Array.AsReadOnly(review.PackageAgreements.ToArray()) };
    private static AppRow FreezeRow(AppRow row) => row with
    {
        Installed = row.Installed with
        { Origins = Array.AsReadOnly(row.Installed.Origins.ToArray()), ObservedVersions = Array.AsReadOnly(row.Installed.ObservedVersions.ToArray()) },
        Catalog = row.Catalog with
        { Observations = Array.AsReadOnly(row.Catalog.Observations.ToArray()), OfficialPageActions = Array.AsReadOnly(row.Catalog.OfficialPageActions.ToArray()) }
    };
    private static string Key(AppRow row) => Upracadabra.Core.Inventory.InstalledInstanceKey.For(row.Installed);
    private string BlockedReason(AppRow row) => FirefoxPrivacyPolicy.BlocksNative(row) ? FirefoxPrivacyPolicy.BlockedReason : row.IsStale || AppStatusEvaluator.IsStale(row.Catalog, clock.GetUtcNow()) ? "Select Check now to verify this installation."
        : row.Catalog.Confidence != MatchConfidence.High || row.Catalog.Outcome != CheckOutcome.Success ? "Package identity or check is uncertain."
        : row.Installed.ConflictingVersions || row.Installed.HasConflictingKnownChannels || row.Catalog.Relation != VersionRelation.Greater ? "Installed version or channel is uncertain."
        : "We couldn’t verify an installer for this app. Select Check now to see the latest options.";
    private sealed class Forward(Action<AppUpdateProgress> action) : IProgress<AppUpdateProgress> { public void Report(AppUpdateProgress value) => action(value); }
}
