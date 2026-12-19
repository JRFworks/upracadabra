using Upracadabra.Core.Catalog;

namespace Upracadabra.Core.AppUpdates;

// Staged, non-mutating Core planner. Not yet registered in production composition.
// Ready means admission for later native preparation, not consent or Apply authority.
public sealed class TieredUpdatePlanner
{
    private sealed record Registration(string Id, UpdateAdapterKind Kind, IUpdatePlanAdapter Adapter);
    private readonly Registration[] adapters;
    private readonly TimeProvider clock;
    public TieredUpdatePlanner(IEnumerable<IUpdatePlanAdapter> adapters, TimeProvider? timeProvider = null)
    {
        this.clock = timeProvider ?? TimeProvider.System;
        this.adapters = adapters.Select(x => new Registration(x.Id,x.Kind,x)).ToArray();
        if (this.adapters.Length > 4 || this.adapters.Any(x => !Identity(x.Id) || !Enum.IsDefined(x.Kind))
            || this.adapters.Select(x=>x.Id).Distinct(StringComparer.Ordinal).Count()!=this.adapters.Length
            || this.adapters.Select(x=>x.Kind).Distinct().Count()!=this.adapters.Length)
            throw new ArgumentException("Register at most one unambiguous adapter of each kind for this product goal.",nameof(adapters));
        this.adapters = this.adapters.OrderBy(x=>(int)x.Kind).ToArray();
    }
    public async Task<UpdatePlanResult> PrepareAsync(UpdatePlanningRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var attempts=new List<UpdatePlanAttempt>(); var alternatives=new List<UpdatePlanCandidate>(); CompatibilityDecision? compatibility=null; UpdatePlanConsentDetails? consent=null;
        UpdatePlanResult Finish(UpdatePlanOutcome outcome,UpdatePlanCandidate? candidate=null)
            => new(outcome,candidate,Array.AsReadOnly(attempts.ToArray())){Alternatives=Array.AsReadOnly(alternatives.ToArray()),Consent=consent,Compatibility=compatibility};
        if (request.PriorAttempt != UpdateAttemptState.NotStarted || !ValidRequest(request,clock.GetUtcNow()))
            return Finish(UpdatePlanOutcome.ReconciliationRequired);
        foreach(var adapter in adapters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ValidRequest(request,clock.GetUtcNow())) return Finish(UpdatePlanOutcome.ReconciliationRequired);
            // A proved manager owner is never taken over by another provider.
            if (request.Ownership.State==UpdateOwnershipState.Managed && request.Ownership.AdapterId!=adapter.Id)
            { attempts.Add(new(adapter.Id,adapter.Kind,UpdatePlanProbeState.NotOwned,"Another adapter owns this exact copy.")); continue; }
            UpdatePlanProbe probe;
            try { probe=await adapter.Adapter.PreparePlanAsync(request,cancellationToken); }
            catch(OperationCanceledException) { throw; }
            catch(Exception) { probe=new(UpdatePlanProbeState.Failed,"Read-only preparation failed."); }
            cancellationToken.ThrowIfCancellationRequested();
            if (!ValidRequest(request,clock.GetUtcNow())) return Finish(UpdatePlanOutcome.ReconciliationRequired);
            if (probe is null || !Enum.IsDefined(probe.State))
            { attempts.Add(new(adapter.Id,adapter.Kind,UpdatePlanProbeState.Indeterminate,"Adapter preparation evidence is missing or unsupported."));return Finish(UpdatePlanOutcome.ReconciliationRequired); }
            if (probe.State==UpdatePlanProbeState.Eligible && !ValidCandidate(request,adapter,probe.Candidate,clock.GetUtcNow()))
                probe=new(UpdatePlanProbeState.Indeterminate,"Prepared target or ownership evidence did not bind this exact copy and goal.");
            if(probe.AlternativeTarget is { } alternative)
            {
                var alternativeGoal=request.Goal with{Version=alternative.Goal?.Version??""};
                var alternativeRequest=new UpdatePlanningRequest(request.Installed,alternativeGoal,request.Ownership,request.PriorAttempt);
                if(probe.State!=UpdatePlanProbeState.NotApplicable || alternative.Goal!=alternativeGoal
                    || !ValidRequest(alternativeRequest,clock.GetUtcNow()) || !ValidCandidate(alternativeRequest,adapter,alternative,clock.GetUtcNow()))
                    probe=new(UpdatePlanProbeState.Indeterminate,"The alternative update could not be bound to this installation.");
                else alternatives.Add(alternative);
            }
            if(probe.Consent is { } proposedConsent)
            {
                if(probe.State!=UpdatePlanProbeState.RequiresConsent || !ValidConsent(request,adapter,proposedConsent,clock.GetUtcNow()))
                    probe=new(UpdatePlanProbeState.Indeterminate,"The update terms could not be retained for exact review.");
                else consent=proposedConsent with{Terms=Array.AsReadOnly(proposedConsent.Terms.ToArray())};
            }
            if(probe.State==UpdatePlanProbeState.RequiresConsent && probe.Consent is null)
                probe=new(UpdatePlanProbeState.Indeterminate,"The exact update terms are missing. Check again.");
            if(probe.Compatibility is { } decision)
            {
                if(probe.State!=UpdatePlanProbeState.CompatibilityReviewRequired || decision.SnapshotFingerprint!=request.SnapshotFingerprint
                    || decision.Goal!=request.Goal || !Fresh(decision.CheckedAt,clock.GetUtcNow()))
                    probe=new(UpdatePlanProbeState.Indeterminate,"The compatibility decision needs a fresh exact review.");
                else compatibility??=decision;
            }
            if(probe.State==UpdatePlanProbeState.CompatibilityReviewRequired && probe.Compatibility is null)
                probe=new(UpdatePlanProbeState.Indeterminate,"Compatibility evidence is missing. Check again.");
            attempts.Add(new(adapter.Id,adapter.Kind,probe.State,BoundReason(probe.Reason)){PreparationFailure=probe.PreparationFailure});
            switch(probe.State)
            {
                case UpdatePlanProbeState.Eligible:
                    // A material migration decision cannot be erased by a later route.
                    return compatibility is null ? Finish(UpdatePlanOutcome.Ready,probe.Candidate) : Finish(UpdatePlanOutcome.CompatibilityReviewRequired);
                case UpdatePlanProbeState.RequiresConsent: return Finish(UpdatePlanOutcome.RequiresConsent);
                case UpdatePlanProbeState.Indeterminate: return Finish(UpdatePlanOutcome.ReconciliationRequired);
                case UpdatePlanProbeState.CompatibilityReviewRequired:
                case UpdatePlanProbeState.Unavailable:
                case UpdatePlanProbeState.NotApplicable:
                case UpdatePlanProbeState.NotOwned:
                case UpdatePlanProbeState.Failed: break;
            }
        }
        return Finish(compatibility is null ? UpdatePlanOutcome.NoEligibleRoute : UpdatePlanOutcome.CompatibilityReviewRequired);
    }
    private static bool ValidRequest(UpdatePlanningRequest request,DateTimeOffset now)
    {
        var app=request.Installed;var owner=request.Ownership;var goal=request.Goal;
        return Identity(app.Identity) && KnownVersion(app.InstalledVersion)
            && !app.ConflictingVersions && !app.IdentityEvidenceIncomplete && !app.HasConflictingKnownChannels
            && (app.InstanceCorrelation is null || app.InstanceCorrelation.IsBounded)
            && Identity(goal.ProductId) && KnownVersion(goal.Version)
            && Enum.IsDefined(goal.Authority) && Enum.IsDefined(goal.VersionKind) && (goal.Channel==app.Channel && app.Channel is not null || goal.ProductId==FirefoxVendorPolicy.Package && goal.Channel=="release" && goal.Authority==ReleaseAuthority.OfficialVendor && goal.VersionKind==UpdateVersionKind.SoftwareProduct && app.FirefoxInstallation?.Binds(app)==true)
            && owner.SnapshotFingerprint==request.SnapshotFingerprint && Fresh(owner.CheckedAt,now)
            && (owner.State==UpdateOwnershipState.NoSupportedManager && owner.AdapterId is null && owner.SourceId is null && owner.PackageId is null
                || owner.State==UpdateOwnershipState.Managed && Identity(owner.AdapterId) && Identity(owner.SourceId) && Identity(owner.PackageId));
    }
    private static bool ValidCandidate(UpdatePlanningRequest request,Registration adapter,UpdatePlanCandidate? candidate,DateTimeOffset now)
    {
        if(candidate is null)return false;
        var app=request.Installed;var owner=request.Ownership;
        if(candidate.AdapterId!=adapter.Id || candidate.SnapshotFingerprint!=request.SnapshotFingerprint || candidate.Goal!=request.Goal
            || !Fresh(candidate.CheckedAt,now) || !Identity(candidate.SourceId) || !Identity(candidate.PackageId) || !KnownVersion(candidate.PackageVersion)
            || request.Goal.VersionKind==UpdateVersionKind.NativePackage && candidate.PackageVersion!=request.Goal.Version
            || !KnownVersion(candidate.InstalledProductVersion)
            || candidate.Relation!=VersionRelation.Greater || candidate.Goal.Version.Equals(app.InstalledVersion,StringComparison.OrdinalIgnoreCase)
            || candidate.Goal.Version.Equals(candidate.InstalledProductVersion,StringComparison.OrdinalIgnoreCase)
            || candidate.Scope is not ("user" or "machine") || app.Scope is not null && candidate.Scope!=app.Scope
            || app.Architecture is not null && candidate.Architecture!=app.Architecture) return false;
        return candidate.ExecutionAuthority switch
        {
            UpdateExecutionAuthority.NativeInstalledBinding => adapter.Kind==UpdateAdapterKind.WinGet && owner.State==UpdateOwnershipState.NoSupportedManager,
            UpdateExecutionAuthority.ExistingManagerOwnership => adapter.Kind is UpdateAdapterKind.Scoop or UpdateAdapterKind.Chocolatey
                && owner.State==UpdateOwnershipState.Managed && owner.AdapterId==adapter.Id
                && owner.SourceId==candidate.SourceId && owner.PackageId==candidate.PackageId,
            UpdateExecutionAuthority.VendorSameInstallation => adapter.Kind==UpdateAdapterKind.Vendor && adapter.Id==FirefoxVendorPolicy.Adapter
                && owner.State==UpdateOwnershipState.NoSupportedManager && candidate.SourceId==FirefoxVendorPolicy.Source && candidate.PackageId==FirefoxVendorPolicy.Package
                && candidate.Goal.VersionKind==UpdateVersionKind.SoftwareProduct && candidate.Goal.Authority==ReleaseAuthority.OfficialVendor
                && candidate.VendorReceipt is {} receipt && receipt.Valid(app,now) && receipt.Target.Version==candidate.Goal.Version && candidate.PackageVersion==candidate.Goal.Version,
            // No automatic migration consent/recipe has been implemented in this slice.
            _ => false
        };
    }
    private static bool ValidConsent(UpdatePlanningRequest request,Registration adapter,UpdatePlanConsentDetails consent,DateTimeOffset now)
        => consent.AdapterId==adapter.Id && consent.SnapshotFingerprint==request.SnapshotFingerprint && consent.Goal==request.Goal
            && Identity(consent.SourceId) && Identity(consent.PackageId) && Enum.IsDefined(consent.Kind) && Fresh(consent.CheckedAt,now)
            && consent.Terms is {Count:>0 and <=32} && consent.Terms.All(x=>x is not null && x.Label is not null && x.Text is not null && x.Url is not null
                && (!string.IsNullOrWhiteSpace(x.Label)||!string.IsNullOrWhiteSpace(x.Text)||!string.IsNullOrWhiteSpace(x.Url))
                && x.Label.Length<=4096 && x.Text.Length<=262144 && x.Url.Length<=4096)
            && consent.Terms.Sum(x=>(long)x.Label.Length+x.Text.Length+x.Url.Length)<=1048576;
    private static bool KnownVersion(string? value) => Identity(value) && !value!.Trim().Equals("unknown",StringComparison.OrdinalIgnoreCase);
    private static bool Fresh(DateTimeOffset at,DateTimeOffset now) => at<=now && now-at<=TimeSpan.FromMinutes(5);
    private static bool Identity(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length<=256;
    private static string BoundReason(string? reason) => string.IsNullOrWhiteSpace(reason)?"No additional preparation detail.":reason[..Math.Min(reason.Length,1024)];
}
