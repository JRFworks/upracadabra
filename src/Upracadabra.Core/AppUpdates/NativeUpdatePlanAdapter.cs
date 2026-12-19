using Upracadabra.Core.Catalog;

namespace Upracadabra.Core.AppUpdates;

// Read-only adapter over the router's existing native proof/issuer boundary.
// No Apply method; an advisory candidate is never an execution receipt.
public sealed class NativeUpdatePlanAdapter(AppRow original, string productId, AppUpdateBackendRouter backend,
    TimeProvider? timeProvider = null) : IUpdatePlanAdapter
{
    private readonly TimeProvider clock=timeProvider??TimeProvider.System;
    public string Id => "winget";
    public UpdateAdapterKind Kind => UpdateAdapterKind.WinGet;
    public async Task<UpdatePlanProbe> PreparePlanAsync(UpdatePlanningRequest request,CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now=clock.GetUtcNow();var binding=original.Catalog.NativeBinding;var release=original.Catalog.Latest;
        if(request.PriorAttempt!=UpdateAttemptState.NotStarted || request.SnapshotFingerprint!=UpdatePlanningRequest.Fingerprint(original.Installed)
            || request.Goal.ProductId!=productId || request.Goal.Channel!=original.Installed.Channel
            || request.Ownership.State!=UpdateOwnershipState.NoSupportedManager
            || request.Ownership.AdapterId is not null || request.Ownership.SourceId is not null || request.Ownership.PackageId is not null
            || request.Ownership.SnapshotFingerprint!=request.SnapshotFingerprint || request.Ownership.CheckedAt>now
            || now-request.Ownership.CheckedAt>TimeSpan.FromMinutes(5)
            || binding is null || !binding.Binds(original.Installed) || binding.ProviderId!=Id
            || release is null || release.SourceId!=ManifestResolver.PublicSourceId || binding.SourceId!=release.SourceId
            || binding.PackageId!=release.PackageId || binding.Channel!=release.Channel)
            return new(UpdatePlanProbeState.Indeterminate,"The installation or update binding changed. Check again.");
        // Product-version normalization needs a reviewed mapping; never strip native components.
        if(request.Goal.VersionKind!=UpdateVersionKind.NativePackage)
            return new(UpdatePlanProbeState.NotApplicable,"This release needs a supported version mapping before it can be prepared.");
        if(!AppUpdateEligibility.CanReview(original,now))
            return new(UpdatePlanProbeState.NotApplicable,"This update check needs to be refreshed.");
        try
        {
            // Planning cannot accept any source terms on the person's behalf.
            var review=await backend.PrepareAsync(original,null,cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();now=clock.GetUtcNow();
            if(review.SourceConsentRequired)return Terms(request,review.SourceAgreements,UpdatePlanConsentKind.Source,now);
            var valid=original.Catalog.NativeTargetProof is null
                ?NativeUpdatePolicy.IsValidInitialSelection(original,review,now)
                :NativeUpdatePolicy.IsValidSelectionRevalidation(original,review,now);
            if(!valid || review.Row.Catalog.NativeBinding?.Binds(review.Row.Installed)!=true)
                return new(UpdatePlanProbeState.Indeterminate,"The prepared update could not be bound to this installation.");
            var proof=review.Row.Catalog.NativeTargetProof!;var target=proof.SelectedTarget;
            var candidate=new UpdatePlanCandidate(Id,request.SnapshotFingerprint,request.Goal with{Version=target.Version},
                target.SourceId,target.PackageId,target.Version,proof.MappedInstalledVersion,review.Row.Installed.Scope,
                review.Row.Installed.Architecture,proof.NativeRelation,UpdateExecutionAuthority.NativeInstalledBinding,proof.ObservedAt);
            if(target.Version!=request.Goal.Version)
                return new(UpdatePlanProbeState.NotApplicable,"A different newer version is supported for this installation. It needs a separate review."){AlternativeTarget=candidate};
            if(review.PackageAgreements.Count>0)return Terms(request,review.PackageAgreements,UpdatePlanConsentKind.Package,now);
            return new(UpdatePlanProbeState.Eligible,"An update is prepared for this exact installation.",candidate);
        }
        catch(OperationCanceledException){throw;}
        catch(AppUpdatePreparationException error)
        {
            var compatibility=new CompatibilityDecisionPolicy().Assess(original,request.Goal,error.Failure,[],clock.GetUtcNow());
            var state=compatibility is not null?UpdatePlanProbeState.CompatibilityReviewRequired:error.Failure.Stage switch{
                AppUpdatePreparationStage.NativeApplicability=>UpdatePlanProbeState.NotApplicable,
                AppUpdatePreparationStage.SourceConnection=>UpdatePlanProbeState.Failed,
                _=>UpdatePlanProbeState.Indeterminate};
            return new(state,state==UpdatePlanProbeState.NotApplicable?"This update does not apply to the current installation."
                :state==UpdatePlanProbeState.Failed?"The update check could not finish.":"The installation needs to be checked again.")
                {PreparationFailure=error.Failure,Compatibility=compatibility};
        }
        catch(Exception error){return new(UpdatePlanProbeState.Indeterminate,"The update binding could not be verified. Check again.")
            {PreparationFailure=AppUpdatePreparationFailure.FromException(error)};}
    }
    private UpdatePlanProbe Terms(UpdatePlanningRequest request,IReadOnlyList<UpdateAgreement> terms,UpdatePlanConsentKind kind,DateTimeOffset now)
        =>new(UpdatePlanProbeState.RequiresConsent,"Review the update terms to continue.")
        {Consent=new(Id,request.SnapshotFingerprint,request.Goal,original.Catalog.Latest!.SourceId,original.Catalog.Latest.PackageId,
            kind,Array.AsReadOnly(terms.ToArray()),now)};
}