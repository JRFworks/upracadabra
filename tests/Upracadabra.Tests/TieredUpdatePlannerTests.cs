using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;
public sealed class TieredUpdatePlannerTests
{
    private static readonly DateTimeOffset Now = new(2026,10,14,16,30,0,TimeSpan.Zero);
    private static InstalledApp App => new("exact-copy", "Fixture", "Vendor", "1.0", "x64", "machine", "stable", ["fixture"])
        { ProductCode = "exact-code", InstallerType = "inno" };
    private static UpdatePlanningRequest Request(string? owner = null, UpdateAttemptState attempt = UpdateAttemptState.NotStarted)
    {
        var app = App;
        return new(app, new("fixture-product", "2.0", "stable", ReleaseAuthority.OfficialVendor),
            new(owner is null ? UpdateOwnershipState.NoSupportedManager : UpdateOwnershipState.Managed,
                UpdatePlanningRequest.Fingerprint(app), Now, owner, owner is null ? null : "fixture-source", owner is null ? null : "fixture-package"), attempt);
    }
    private static UpdatePlanCandidate Candidate(UpdatePlanningRequest request, string id, UpdateExecutionAuthority authority)
        => new(id, request.SnapshotFingerprint, request.Goal, "fixture-source", "fixture-package", "20.0-package",
            "1.0", "machine", "x64", VersionRelation.Greater, authority, Now);
    private static Adapter Native(List<string>? order = null) => new("winget", UpdateAdapterKind.WinGet,
        r => new(UpdatePlanProbeState.Eligible, "Exact native target", Candidate(r,"winget",UpdateExecutionAuthority.NativeInstalledBinding)), order);
    private static TieredUpdatePlanner Planner(params IUpdatePlanAdapter[] adapters) => new(adapters,new Clock());
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class Adapter(string id, UpdateAdapterKind kind, Func<UpdatePlanningRequest,UpdatePlanProbe> prepare,
        List<string>? order = null) : IUpdatePlanAdapter
    {
        public string Id => id; public UpdateAdapterKind Kind => kind; public int Calls;
        public Task<UpdatePlanProbe> PreparePlanAsync(UpdatePlanningRequest request,CancellationToken ct)
        { Calls++; order?.Add(id); ct.ThrowIfCancellationRequested(); return Task.FromResult(prepare(request)); }
    }
    [Fact] public async Task RegistrationOrderDoesNotOverrideWinGetPreference()
    {
        var order=new List<string>(); var native=Native(order);
        var vendor=new Adapter("vendor",UpdateAdapterKind.Vendor,_=>new(UpdatePlanProbeState.NotApplicable,"No recipe"),order);
        var result=await Planner(vendor,native).PrepareAsync(Request(),default);
        Assert.Equal(UpdatePlanOutcome.Ready,result.Outcome);Assert.Equal("winget",result.Candidate!.AdapterId);
        Assert.Equal(new[]{"winget"},order);Assert.Equal(0,vendor.Calls);
    }
    [Fact] public async Task ProvedScoopOwnerPreventsWinGetTakeoverAndRoutesSameCopy()
    {
        var native=Native();var request=Request("scoop");
        var scoop=new Adapter("scoop",UpdateAdapterKind.Scoop,r=>new(UpdatePlanProbeState.Eligible,"Owned copy",Candidate(r,"scoop",UpdateExecutionAuthority.ExistingManagerOwnership)));
        var result=await Planner(scoop,native).PrepareAsync(request,default);
        Assert.Equal(UpdatePlanOutcome.Ready,result.Outcome);Assert.Equal("scoop",result.Candidate!.AdapterId);
        Assert.Equal(0,native.Calls);Assert.Equal(1,scoop.Calls);Assert.Equal(UpdatePlanProbeState.NotOwned,result.Attempts[0].State);
    }
    [Fact] public async Task MissingOrNonOwningManagersContinueReadOnlyPreparationInOrder()
    {
        var order=new List<string>();
        var native=new Adapter("winget",UpdateAdapterKind.WinGet,_=>new(UpdatePlanProbeState.NotApplicable,"Native availability false"),order);
        var scoop=new Adapter("scoop",UpdateAdapterKind.Scoop,_=>new(UpdatePlanProbeState.Unavailable,"No manager"),order);
        var chocolatey=new Adapter("chocolatey",UpdateAdapterKind.Chocolatey,_=>new(UpdatePlanProbeState.NotOwned,"Package absent; upgrade could install another copy"),order);
        var result=await Planner(chocolatey,scoop,native).PrepareAsync(Request(),default);
        Assert.Equal(new[]{"winget","scoop","chocolatey"},order);Assert.Equal(UpdatePlanOutcome.NoEligibleRoute,result.Outcome);
        Assert.Null(result.Candidate);Assert.Equal(3,result.Attempts.Count);
    }
    [Fact] public async Task UnmanagedCopyCannotBorrowScoopPackageAuthority()
    {
        var scoop=new Adapter("scoop",UpdateAdapterKind.Scoop,r=>new(UpdatePlanProbeState.Eligible,"Unproved adoption",Candidate(r,"scoop",UpdateExecutionAuthority.ExistingManagerOwnership)));
        var result=await Planner(scoop).PrepareAsync(Request(),default);
        Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Null(result.Candidate);
    }
    [Theory]
    [InlineData("fingerprint")][InlineData("product")][InlineData("version")][InlineData("channel")]
    [InlineData("scope")][InlineData("architecture")][InlineData("same-raw")][InlineData("same-mapped")]
    [InlineData("equal")][InlineData("unknown")][InlineData("stale")][InlineData("future")]
    [InlineData("authority")][InlineData("adapter")][InlineData("source")][InlineData("package")]
    public async Task IneligibleEvidenceCannotCreateReadyOrTryAnotherRoute(string change)
    {
        var request=Request();var candidate=Candidate(request,"winget",UpdateExecutionAuthority.NativeInstalledBinding);
        candidate=change switch {
            "fingerprint"=>candidate with{SnapshotFingerprint="another-copy"},
            "product"=>candidate with{Goal=candidate.Goal with{ProductId="another-product"}},
            "version"=>candidate with{Goal=candidate.Goal with{Version="9.0"}},
            "channel"=>candidate with{Goal=candidate.Goal with{Channel="beta"}},
            "scope"=>candidate with{Scope="user"}, "architecture"=>candidate with{Architecture="arm64"},
            "same-raw"=>candidate with{Goal=candidate.Goal with{Version="1.0"}},
            "same-mapped"=>candidate with{InstalledProductVersion="2.0"},
            "equal"=>candidate with{Relation=VersionRelation.Equal},"unknown"=>candidate with{Relation=VersionRelation.Unknown},
            "stale"=>candidate with{CheckedAt=Now.AddMinutes(-6)},"future"=>candidate with{CheckedAt=Now.AddSeconds(1)},
            "authority"=>candidate with{ExecutionAuthority=UpdateExecutionAuthority.SupportedMigration},
            "adapter"=>candidate with{AdapterId="vendor"},"source"=>candidate with{SourceId=""},
            _=>candidate with{PackageId=""}
        };
        var first=new Adapter("winget",UpdateAdapterKind.WinGet,_=>new(UpdatePlanProbeState.Eligible,"Invalid",candidate));
        var next=new Adapter("vendor",UpdateAdapterKind.Vendor,_=>new(UpdatePlanProbeState.NotApplicable,"Unused"));
        var result=await Planner(first,next).PrepareAsync(request,default);
        Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Null(result.Candidate);Assert.Equal(0,next.Calls);
    }
    [Theory][InlineData(UpdateOwnershipState.Unknown)][InlineData(UpdateOwnershipState.Conflict)]
    public async Task UnknownOrConflictingOwnershipStopsBeforeAdapterPreparation(UpdateOwnershipState state)
    {
        var original=Request();var request=new UpdatePlanningRequest(original.Installed,original.Goal,original.Ownership with{State=state});
        var native=Native();var result=await Planner(native).PrepareAsync(request,default);
        Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Equal(0,native.Calls);
    }
    [Theory][InlineData("stale")][InlineData("future")][InlineData("copy")]
    public async Task OwnershipMustBeFreshAndBoundToThisSnapshot(string change)
    {
        var original=Request();var owner=change switch{"stale"=>original.Ownership with{CheckedAt=Now.AddMinutes(-6)},
            "future"=>original.Ownership with{CheckedAt=Now.AddSeconds(1)},_=>original.Ownership with{SnapshotFingerprint="other"}};
        var native=Native();var result=await Planner(native).PrepareAsync(new(original.Installed,original.Goal,owner),default);
        Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Equal(0,native.Calls);
    }
    [Fact] public async Task KnownCompatibilityDecisionRemainsWhenAnotherManagerDoesNotOwnTheCopy()
    {
        var baseline=Request();var goal=baseline.Goal with{VersionKind=UpdateVersionKind.NativePackage};
        var request=new UpdatePlanningRequest(baseline.Installed,goal,baseline.Ownership);
        var target=new ReleaseMetadata(ManifestResolver.PublicSourceId,"Fixture.Product","2.0","stable","x64","wix",null){Scope="machine",IsApplicable=false};
        var binding=new Upracadabra.Core.Providers.ProviderBinding("winget",target.SourceId,target.PackageId,"stable",request.Installed.Identity,"machine","x64",request.Installed.ProductCode,null){InstalledVersion="1.0"};
        var row=new AppRow(request.Installed,new(MatchConfidence.High,CheckOutcome.Success,target,VersionRelation.Greater,Now,"Exact fixture"){NativeBinding=binding},AppStatus.UpdateAvailable,false);
        var refusal=new AppUpdatePreparationFailure(AppUpdatePreparationStage.NativeApplicability,"Fixture refusal","Bound native result",UpdateErrorOrigin.ManagedPolicy,null,null,[new(AppUpdatePreparationStage.NativeApplicability,Now,"Native check",true,NativeUpdateAvailable:false,NativeDefault:target)]);
        var decision=new CompatibilityDecisionPolicy().Assess(row,request.Goal,refusal,[],Now)!;
        var native=new Adapter("winget",UpdateAdapterKind.WinGet,_=>new(UpdatePlanProbeState.CompatibilityReviewRequired,"Review options"){Compatibility=decision});
        var scoop=new Adapter("scoop",UpdateAdapterKind.Scoop,_=>new(UpdatePlanProbeState.NotOwned,"Separate copy"));
        var result=await Planner(scoop,native).PrepareAsync(request,default);
        Assert.Equal(UpdatePlanOutcome.CompatibilityReviewRequired,result.Outcome);Assert.Null(result.Candidate);Assert.Same(decision,result.Compatibility);Assert.Equal(1,scoop.Calls);
    }
    [Fact] public async Task NewTermsStopWithoutSilentAlternateProviderOrCandidate()
    {
        var native=new Adapter("winget",UpdateAdapterKind.WinGet,r=>new(UpdatePlanProbeState.RequiresConsent,"Actual source terms"){Consent=new("winget",r.SnapshotFingerprint,r.Goal,"fixture-source","fixture-package",UpdatePlanConsentKind.Source,[new("Party","Exact terms","")],Now)});
        var next=new Adapter("scoop",UpdateAdapterKind.Scoop,_=>new(UpdatePlanProbeState.NotOwned,"Unused"));
        var result=await Planner(native,next).PrepareAsync(Request(),default);
        Assert.Equal(UpdatePlanOutcome.RequiresConsent,result.Outcome);Assert.Null(result.Candidate);Assert.Equal(0,next.Calls);
    }
    [Fact] public async Task PossibleInstallerSideEffectsRequireReconciliationWithoutFallback()
    {
        var native=Native();var result=await Planner(native).PrepareAsync(Request(attempt:UpdateAttemptState.MayHaveChangedInstallation),default);
        Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Empty(result.Attempts);Assert.Equal(0,native.Calls);
    }
    [Fact] public async Task ReadOnlyCheckFailureIsRetainedAndDoesNotBlockIndependentPreparation()
    {
        var failing=new Adapter("winget",UpdateAdapterKind.WinGet,_=>throw new IOException("Do not expose private exception data"));
        var next=new Adapter("scoop",UpdateAdapterKind.Scoop,_=>new(UpdatePlanProbeState.Unavailable,"No manager"));
        var result=await Planner(failing,next).PrepareAsync(Request(),default);
        Assert.Equal(UpdatePlanOutcome.NoEligibleRoute,result.Outcome);Assert.Equal(UpdatePlanProbeState.Failed,result.Attempts[0].State);
        Assert.DoesNotContain("private",result.Attempts[0].Reason);Assert.Equal(1,next.Calls);
    }
    [Fact] public async Task CancellationNeverBecomesFailureOrStartsTheNextAdapter()
    {
        var cancelling=new Adapter("winget",UpdateAdapterKind.WinGet,_=>throw new OperationCanceledException());
        var next=new Adapter("scoop",UpdateAdapterKind.Scoop,_=>new(UpdatePlanProbeState.Unavailable,"Unused"));
        await Assert.ThrowsAsync<OperationCanceledException>(()=>Planner(cancelling,next).PrepareAsync(Request(),default));Assert.Equal(0,next.Calls);
    }
    [Fact] public async Task PreCancelledRequestRunsNoAdapter()
    {
        var native=Native();using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(()=>Planner(native).PrepareAsync(Request(),cancellation.Token));Assert.Equal(0,native.Calls);
    }
    [Fact] public async Task DiscoveryAuthorityAndManagerPackageVersionAreNotRewritten()
    {
        var original=Request();var request=new UpdatePlanningRequest(original.Installed,original.Goal with{Authority=ReleaseAuthority.CommunityReport},original.Ownership);
        var result=await Planner(Native()).PrepareAsync(request,default);
        Assert.Equal(ReleaseAuthority.CommunityReport,result.Candidate!.Goal.Authority);
        Assert.Equal("20.0-package",result.Candidate.PackageVersion);Assert.Equal("2.0",result.Candidate.Goal.Version);Assert.Equal("1.0",request.Installed.InstalledVersion);
    }
    [Theory]
    [InlineData("raw","Unknown")][InlineData("raw","UNKNOWN")][InlineData("raw"," Unknown ")]
    [InlineData("goal","Unknown")][InlineData("goal","UNKNOWN")][InlineData("goal"," Unknown ")]
    [InlineData("mapped","Unknown")][InlineData("mapped","UNKNOWN")][InlineData("mapped"," Unknown ")]
    public async Task UnknownVersionSentinelsNeverBecomeReady(string field,string token)
    {
        var baseline=Request();var app=field=="raw"?baseline.Installed with{InstalledVersion=token}:baseline.Installed;
        var goal=field=="goal"?baseline.Goal with{Version=token}:baseline.Goal;
        var request=new UpdatePlanningRequest(app,goal,baseline.Ownership with{SnapshotFingerprint=UpdatePlanningRequest.Fingerprint(app)});
        var native=new Adapter("winget",UpdateAdapterKind.WinGet,r=>new(UpdatePlanProbeState.Eligible,"Claimed comparison",
            Candidate(r,"winget",UpdateExecutionAuthority.NativeInstalledBinding) with{InstalledProductVersion=field=="mapped"?token:"1.0"}));
        var result=await Planner(native).PrepareAsync(request,default);
        Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Null(result.Candidate);
    }
    [Fact] public void RequestCopiesMutableInventoryCollections()
    {
        var origins=new List<string>{"original"};var versions=new List<string?>{"1.0"};var app=App with{Origins=origins,ObservedVersions=versions};
        var owner=new UpdateOwnershipEvidence(UpdateOwnershipState.NoSupportedManager,UpdatePlanningRequest.Fingerprint(app),Now);
        var request=new UpdatePlanningRequest(app,Request().Goal,owner);origins.Clear();versions.Clear();
        Assert.Single(request.Installed.Origins);Assert.Single(request.Installed.ObservedVersions);
        Assert.Equal(request.SnapshotFingerprint,UpdatePlanningRequest.Fingerprint(request.Installed));
    }
    [Fact] public void DuplicateAdapterIdsCannotMakeRoutingAmbiguous()
        => Assert.Throws<ArgumentException>(()=>Planner(Native(),Native()));

    [Theory][InlineData("null-goal")][InlineData("same-version")][InlineData("wrong-channel")][InlineData("unknown")]
    public async Task MalformedAlternativeNeverEscapesAsAnOffer(string change)
    {
        var first=new Adapter("winget",UpdateAdapterKind.WinGet,r=>{
            var alternative=Candidate(r,"winget",UpdateExecutionAuthority.NativeInstalledBinding);
            alternative=alternative with{Goal=change switch{"null-goal"=>null!,"same-version"=>r.Goal with{Version="1.0"},"unknown"=>r.Goal with{Version="Unknown"},_=>r.Goal with{Channel="beta"}}};
            return new(UpdatePlanProbeState.NotApplicable,"Alternative"){AlternativeTarget=alternative};
        });
        var result=await Planner(first).PrepareAsync(Request(),default);
        Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Empty(result.Alternatives);Assert.Null(result.Candidate);
    }
    [Theory][InlineData("snapshot")][InlineData("goal")][InlineData("adapter")][InlineData("stale")]
    [InlineData("null-terms")][InlineData("empty-terms")][InlineData("null-entry")][InlineData("blank-entry")][InlineData("oversized")]
    public async Task InvalidConsentCannotBecomeAReviewProposal(string change)
    {
        var first=new Adapter("winget",UpdateAdapterKind.WinGet,r=>{
            var consent=new UpdatePlanConsentDetails("winget",r.SnapshotFingerprint,r.Goal,"source","package",UpdatePlanConsentKind.Source,[new("Party","Terms","https://example.test/terms")],Now);
            consent=change switch{
                "snapshot"=>consent with{SnapshotFingerprint="other"},"goal"=>consent with{Goal=r.Goal with{Version="3.0"}},
                "adapter"=>consent with{AdapterId="other"},"stale"=>consent with{CheckedAt=Now.AddMinutes(-6)},
                "null-terms"=>consent with{Terms=null!},"empty-terms"=>consent with{Terms=[]},"null-entry"=>consent with{Terms=[null!]},
                "blank-entry"=>consent with{Terms=[new(" "," "," ")]},_=>consent with{Terms=[new("Party",new string('x',262145),"")]}};
            return new(UpdatePlanProbeState.RequiresConsent,"Terms"){Consent=consent};
        });
        var result=await Planner(first).PrepareAsync(Request(),default);
        Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Null(result.Consent);Assert.Null(result.Candidate);
    }

    [Fact] public async Task TermsWithoutActualPayloadRequireAFreshCheckRatherThanAnEmptyConsent()
    {
        var native=new Adapter("winget",UpdateAdapterKind.WinGet,_=>new(UpdatePlanProbeState.RequiresConsent,"Missing text"));
        var result=await Planner(native).PrepareAsync(Request(),default);
        Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Null(result.Consent);
    }
    [Theory][InlineData("Unknown")][InlineData(" UNKNOWN ")]
    public async Task AnUnknownPackageVersionCannotCreateReadiness(string version)
    {
        var native=new Adapter("winget",UpdateAdapterKind.WinGet,r=>new(UpdatePlanProbeState.Eligible,"Claimed mapping",Candidate(r,"winget",UpdateExecutionAuthority.NativeInstalledBinding) with{PackageVersion=version}));
        var result=await Planner(native).PrepareAsync(Request(),default);Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Null(result.Candidate);
    }
}
