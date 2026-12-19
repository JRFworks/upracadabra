using Upracadabra.Core.Catalog;

namespace Upracadabra.Core.AppUpdates;

public sealed class AppUpdateCoordinator(IAppUpdateBackend backend, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private int busy;
    private AppUpdateReview? issued;
    private string? issuedFingerprint;
    public bool IsBusy => Volatile.Read(ref busy) != 0;
    public AppUpdateProgress Progress { get; private set; } = new(AppUpdatePhase.Finished);
    public async Task<AppUpdateReview> PrepareAsync(AppRow row, IReadOnlyList<UpdateAgreement>? acceptedSourceTerms, CancellationToken cancellationToken)
    {
        Enter();
        Progress = new(AppUpdatePhase.Preparing);
        try
        {
            if (!AppUpdateEligibility.CanReview(row, clock.GetUtcNow())) throw new InvalidOperationException("Refresh this application before reviewing an update.");
            if (acceptedSourceTerms is not null && (issued is not { SourceConsentRequired: true }
                || issuedFingerprint != issued.Fingerprint || !issued.SourceAgreements.SequenceEqual(acceptedSourceTerms)
                || clock.GetUtcNow() - issued.CreatedAt > TimeSpan.FromMinutes(5)
                || issued.Row.Installed != row.Installed || issued.Row.Catalog.Latest != row.Catalog.Latest))
                throw new InvalidOperationException("Source terms changed. Review them again.");
            issued = null; issuedFingerprint = null;
            cancellationToken.ThrowIfCancellationRequested();
            var review = await backend.PrepareAsync(row, acceptedSourceTerms, cancellationToken);
            issued = review with { SourceAgreements = review.SourceAgreements.ToArray(), PackageAgreements = review.PackageAgreements.ToArray(), CreatedAt = clock.GetUtcNow() };
            issuedFingerprint = issued.Fingerprint;
            return issued;
        }
        finally { Volatile.Write(ref busy, 0); }
    }
    public async Task<AppUpdateResult> ConfirmAsync(AppUpdateReview review, string confirmedFingerprint, IProgress<AppUpdateProgress> progress, CancellationToken cancellationToken, DisplayedEffectsConsent? effectsConsent = null)
    {
        Enter();
        try
        {
            if (issued is null || !ReferenceEquals(issued, review) || review.SourceConsentRequired || issuedFingerprint != review.Fingerprint
                || issuedFingerprint != confirmedFingerprint || clock.GetUtcNow() - issued.CreatedAt > TimeSpan.FromMinutes(5)
                || !AppUpdateEligibility.CanReview(review.Row, clock.GetUtcNow()))
                throw new InvalidOperationException("This confirmation is no longer valid. Review the update again.");
            issued = null; issuedFingerprint = null; // Single-use even if revalidation fails.
            var grant = MaterialEffectsPolicy.Required(review) ? MaterialEffectsPolicy.Grant(review,effectsConsent,Guid.NewGuid(),confirmedFingerprint) : null;
            // Preserve native session ordering; effects authority is created only after revalidation.
            await using var nativeScope=grant is null?(backend as IConfirmedUpdateBatchBackend)?.BeginConfirmedBatch([review])??EmptyUpdateBatchScope.Instance:EmptyUpdateBatchScope.Instance;
            AppUpdateReview fresh;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                Progress = new(AppUpdatePhase.Preparing); progress.Report(Progress);
                fresh = await backend.PrepareAsync(review.Row, review.SourceAgreements, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch(OperationCanceledException)
            {return new(false,"Update canceled. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};}
            if (fresh.SourceConsentRequired || fresh.Fingerprint != review.Fingerprint)
                throw new InvalidOperationException("The application, installer, source or terms changed. Review the update again.");
            if (grant is not null) fresh = backend is IMaterialEffectsGrantIssuer issuer ? issuer.AuthorizeEffects(fresh,grant)
                : throw new InvalidOperationException("Material-effects authorization is unavailable.");
            await using var batchScope=grant is not null?(backend as IConfirmedUpdateBatchBackend)?.BeginConfirmedBatch([fresh])??EmptyUpdateBatchScope.Instance:EmptyUpdateBatchScope.Instance;
            return await backend.ApplyAsync(fresh, new ForwardProgress(value => { Progress = value; progress.Report(value); }), cancellationToken);
        }
        finally { Progress = new(AppUpdatePhase.Finished); Volatile.Write(ref busy, 0); }
    }
    private void Enter()
    { if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) throw new InvalidOperationException("Another update operation is still running."); }
    private sealed class ForwardProgress(Action<AppUpdateProgress> report) : IProgress<AppUpdateProgress>
    { public void Report(AppUpdateProgress value) => report(value); }
}
