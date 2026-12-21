using System.Runtime.CompilerServices;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
namespace Upracadabra.Core.AppUpdates;
public sealed record AppUpdateBackendRegistration(string ProviderId, string SourceId, IAppUpdateBackend Backend);
public sealed class AppUpdateBackendRouter(IEnumerable<AppUpdateBackendRegistration> registrations) : IAppUpdateBackend, IConfirmedUpdateBatchBackend, IMaterialEffectsGrantIssuer
{
    private readonly Dictionary<(string Provider, string Source), IAppUpdateBackend> routes = registrations.ToDictionary(x => (x.ProviderId, x.SourceId), x => x.Backend);
    private readonly ConditionalWeakTable<AppUpdateReview, Issued> issued = new();
    private sealed record Issued(IAppUpdateBackend Backend, string Fingerprint);
    public async Task<AppUpdateReview> PrepareAsync(AppRow row, IReadOnlyList<UpdateAgreement>? acceptedSourceTerms, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested(); var backend = Route(row);
        var review = await backend.PrepareAsync(row, acceptedSourceTerms, cancellationToken);
        if (row.Catalog.PythonSetup is not null)
        {
            PythonSetupBackend.RequireReview(review);
            if (!ReferenceEquals(row, review.Row) || !ReferenceEquals(Route(review.Row), backend))
                throw new InvalidOperationException("The reviewed Python installation changed.");
            issued.Add(review, new(backend, review.Fingerprint));
            return review;
        }
        if (row.Catalog.VendorTarget is not null)
        {
            FirefoxVendorBackend.RequirePreparedReview(review);
            if (UpdatePlanningRequest.Fingerprint(row.Installed) != UpdatePlanningRequest.Fingerprint(review.Row.Installed)
                || row.Catalog.VendorTarget != review.Row.Catalog.VendorTarget || !ReferenceEquals(Route(review.Row), backend))
                throw new InvalidOperationException("Vendor execution changed the original copy or selected target.");
            issued.Add(review, new(backend, review.Fingerprint)); return review;
        }
        var original = row.Installed; var fresh = review.Row.Installed; var target = row.Catalog.Latest!; var selected = review.Row.Catalog.Latest;
        if (fresh.Identity != original.Identity || fresh.ProductCode != original.ProductCode || fresh.PackageFamilyName != original.PackageFamilyName
            || fresh.InstalledVersion != original.InstalledVersion || fresh.Channel != original.Channel
            || fresh.IdentityEvidenceIncomplete != original.IdentityEvidenceIncomplete
            || fresh.InstanceCorrelation != original.InstanceCorrelation
            || !fresh.IdentityEvidence.SequenceEqual(original.IdentityEvidence)
            || !fresh.ObservedChannels.SequenceEqual(original.ObservedChannels)
            || original.Scope is not null && original.Scope != fresh.Scope || original.Architecture is not null && original.Architecture != fresh.Architecture
            || selected is null || target.SourceId != selected.SourceId || target.PackageId != selected.PackageId || target.Channel != selected.Channel)
            throw new InvalidOperationException("Execution provider changed the reviewed installation or release target.");
        if (row.Catalog.NativeTargetProof is null && review.Row.Catalog.NativeTargetProof is not null)
        {
            if (!NativeUpdatePolicy.IsValidInitialSelection(row, review, DateTimeOffset.UtcNow)
                || backend is not IInitialNativeTargetIssuer issuer || !issuer.TryConsumeInitialSelection(row, review))
                throw new InvalidOperationException("This exact initial native selection was not issued for the original installation and catalog check.");
        }
        else if (row.Catalog.NativeTargetProof is not null)
        {
            if (!NativeUpdatePolicy.IsValidSelectionRevalidation(row, review, DateTimeOffset.UtcNow))
                throw new InvalidOperationException("The reviewed native selection or its provenance changed.");
        }
        else if (target.Version != selected.Version)
            throw new InvalidOperationException("Execution provider changed the reviewed release target.");
        // The execution provider may prove previously unknown scope/architecture during preparation.
        // Bind those independently established facts without permitting a changed known fact.
        var binding = row.Catalog.NativeBinding! with { Scope = fresh.Scope, Architecture = fresh.Architecture };
        review = review with { Row = review.Row with { Catalog = review.Row.Catalog with { NativeBinding = binding } } };
        if (!ReferenceEquals(Route(review.Row), backend)) throw new InvalidOperationException("Execution provider changed during preparation.");
        issued.Add(review, new(backend, review.Fingerprint)); return review;
    }
    public AppUpdateReview AuthorizeEffects(AppUpdateReview fresh, MaterialEffectsGrant grant)
    {
        if (!issued.TryGetValue(fresh,out var registration) || registration.Fingerprint != fresh.Fingerprint
            || !ReferenceEquals(Route(fresh.Row),registration.Backend) || registration.Backend is not IMaterialEffectsGrantIssuer issuer)
            throw new InvalidOperationException("This router did not issue the unchanged privacy review.");
        var authorized=issuer.AuthorizeEffects(fresh,grant);MaterialEffectsPolicy.RequireGrant(authorized);
        if(authorized.CanonicalFingerprint!=fresh.CanonicalFingerprint||authorized.MaterialConsent!=grant)throw new InvalidOperationException("The adapter changed the authorized material-effects review.");
        issued.Remove(fresh);issued.Add(authorized,new(registration.Backend,authorized.Fingerprint));return authorized;
    }
    public async Task<AppUpdateResult> ApplyAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken cancellationToken)
    {
        if (!issued.TryGetValue(review, out var registration) || registration.Fingerprint != review.Fingerprint || !ReferenceEquals(Route(review.Row), registration.Backend))
            throw new InvalidOperationException("This router did not issue the unchanged execution review.");
        if(MaterialEffectsPolicy.Required(review)||review.MaterialConsent is not null)MaterialEffectsPolicy.RequireGrant(review);
        issued.Remove(review);
        if (cancellationToken.IsCancellationRequested)
            return new AppUpdateResult(false, "Cancelled before start. No installer started.", "Cancelled") { CompletionEvidence = UpdateCompletionEvidence.NoMutation };
        if(UpdaterDependencyPolicy.IsDependency(review.Row.Installed,review.Row.Catalog.Latest?.SourceId,review.Row.Catalog.Latest?.PackageId))
            foreach(var boundary in routes.Values.OfType<IDependencyBatchBoundary>())await boundary.DrainDependencyWorkersAsync();
        return await registration.Backend.ApplyAsync(review, progress, cancellationToken);
    }
    public IAsyncDisposable BeginConfirmedBatch(IReadOnlyList<AppUpdateReview> reviews)
    {
        var leases=new List<IAsyncDisposable>();
        try{foreach(var group in reviews.GroupBy(x=>Route(x.Row)))if(group.Key is IConfirmedUpdateBatchBackend scoped)leases.Add(scoped.BeginConfirmedBatch(group.ToArray()));return new BatchScopes(leases);}
        catch{foreach(var lease in leases)lease.DisposeAsync().AsTask().GetAwaiter().GetResult();throw;}
    }
    private sealed class BatchScopes(List<IAsyncDisposable> leases):IAsyncDisposable
    {
        public async ValueTask DisposeAsync(){List<Exception>? errors=null;foreach(var lease in leases.AsEnumerable().Reverse())try{await lease.DisposeAsync();}catch(Exception error){(errors??=[]).Add(error);}leases.Clear();if(errors is not null)throw new AggregateException(errors);}
    }
    private IAppUpdateBackend Route(AppRow row)
    {
        if (row.Catalog.PythonSetup is not null)
        {
            if (!AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow)
                || !routes.TryGetValue((PythonSetupPolicy.Adapter, PythonSetupPolicy.Source), out var python))
                throw new InvalidOperationException("The Python update can no longer be verified.");
            return python;
        }
        if (row.Catalog.VendorTarget is { } vendor)
        {
            if (!vendor.Binds(row.Installed, DateTimeOffset.UtcNow) || row.Catalog.IdentityConflict
                || !routes.TryGetValue((FirefoxVendorPolicy.Adapter, FirefoxVendorPolicy.Source), out var executor))
                throw new InvalidOperationException("No registered executor for this proven vendor target.");
            return executor;
        }
        if (FirefoxPrivacyPolicy.BlocksNative(row)) throw new InvalidOperationException(FirefoxPrivacyPolicy.BlockedReason);
        var binding = row.Catalog.NativeBinding; var release = row.Catalog.Latest;
        if (binding is null || !binding.Binds(row.Installed) || release is null || binding.SourceId != release.SourceId
            || binding.PackageId != release.PackageId || binding.Channel != release.Channel
            || !routes.TryGetValue((binding.ProviderId, binding.SourceId), out var backend))
            throw new InvalidOperationException("No registered execution provider for this exact installed/source/package binding.");
        return backend;
    }
}
