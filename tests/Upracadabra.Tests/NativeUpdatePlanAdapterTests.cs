using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;
public sealed class NativeUpdatePlanAdapterTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private sealed class Clock:TimeProvider { public override DateTimeOffset GetUtcNow()=>Now; }
    private static AppRow Row(string greatest="2.0")
    {
        var app=new InstalledApp("exact-copy","Fixture","Publisher","1.0","x64","machine","",["synthetic"])
            {ProductCode="old-code",InstallerType="msi"};
        return NativeScanFixture.Available(new(app,new(MatchConfidence.High,CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId,"Fixture.App",greatest,"","unknown","unknown",null){Scope="machine",SourceUpdatedAt=Now.AddMinutes(-1)},VersionRelation.Greater,Now,"Exact fixture")
            {NativeBinding=new("winget",ManifestResolver.PublicSourceId,"Fixture.App","",app.Identity,app.Scope,app.Architecture,app.ProductCode,null){InstalledVersion=app.InstalledVersion}},AppStatus.UpdateAvailable,false));
    }
    private static UpdatePlanningRequest Request(AppRow row,string? goal=null,UpdateVersionKind kind=UpdateVersionKind.NativePackage)
        =>new(row.Installed,new("fixture-product",goal??row.Catalog.Latest!.Version,"",ReleaseAuthority.CommunityCatalog){VersionKind=kind},
            new(UpdateOwnershipState.NoSupportedManager,UpdatePlanningRequest.Fingerprint(row.Installed),Now));
    private sealed class Backend:IAppUpdateBackend,IInitialNativeTargetIssuer
    {
        private readonly Dictionary<AppUpdateReview,AppRow> issued=new(ReferenceEqualityComparer.Instance);
        public string NativeVersion="2.0";public string? FreshScope,FreshArchitecture,NativePackage;
        public bool Available=true,SourceTerms,PackageTerms;public int Prepares,Applies,AcceptedTermCalls;
        public List<UpdateAgreement> Terms=[new("Named party","Exact legal text.","https://example.test/terms")];
        public AppUpdatePreparationFailure? Failure;public Action? BeforeReturn;
        public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct)
        {
            Prepares++;if(terms is not null)AcceptedTermCalls++;ct.ThrowIfCancellationRequested();
            if(Failure is not null)throw new AppUpdatePreparationException(Failure);
            if(!Available)
            {
                var step=new AppUpdatePreparationStep(AppUpdatePreparationStage.NativeApplicability,Now,"Availability/default read",true,NativeUpdateAvailable:false,
                    NativeDefault:row.Catalog.Latest! with{Version=NativeVersion});
                throw new AppUpdatePreparationException(AppUpdatePreparationFailure.FromException(new InvalidOperationException("Unavailable"),AppUpdatePreparationStage.NativeApplicability,[step]));
            }
            if(SourceTerms)return Task.FromResult(new AppUpdateReview(row,"Publisher",Terms,[],true,Now));
            var selected=row.Catalog.Latest! with{Version=NativeVersion,PackageId=NativePackage??row.Catalog.Latest.PackageId};
            var proof=new NativeUpdateTargetProof(row.Catalog.Latest!,selected,row.Installed.Identity,row.Installed.InstalledVersion!,"1.0","machine",true,VersionRelation.Greater,Now,selected.SourceUpdatedAt!.Value);
            var review=new AppUpdateReview(row with{Installed=row.Installed with{Scope=FreshScope??row.Installed.Scope,Architecture=FreshArchitecture??row.Installed.Architecture},
                Catalog=row.Catalog with{Latest=selected,NativeTargetProof=proof}},"Publisher",[],PackageTerms?Terms:[],false,Now)
                {SelectionMode=NativeSelectionMode.NativeInstalledAwareV1,InstallerSignature="Bound synthetic manifest"};
            issued.Add(review,row);BeforeReturn?.Invoke();return Task.FromResult(review);
        }
        public bool TryConsumeInitialSelection(AppRow original,AppUpdateReview review)=>issued.Remove(review,out var input)&&ReferenceEquals(input,original);
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
        {Applies++;throw new InvalidOperationException("Planning must never call Apply.");}
    }
    private static NativeUpdatePlanAdapter Adapter(AppRow row,Backend backend)
        =>new(row,"fixture-product",new([new("winget",ManifestResolver.PublicSourceId,backend)]),new Clock());
    [Fact] public async Task ExactNativeProofProducesAdvisoryReadinessWithoutApply()
    {
        var row=Row();var backend=new Backend();var request=Request(row);var probe=await Adapter(row,backend).PreparePlanAsync(request,default);
        Assert.Equal(UpdatePlanProbeState.Eligible,probe.State);Assert.Equal(request.Goal,probe.Candidate!.Goal);
        Assert.Equal(request.SnapshotFingerprint,probe.Candidate.SnapshotFingerprint);Assert.Equal("2.0",probe.Candidate.PackageVersion);
        Assert.Equal(1,backend.Prepares);Assert.Equal(0,backend.Applies);Assert.Equal(0,backend.AcceptedTermCalls);
    }
    [Fact] public async Task FalseAvailabilityAndNewerDefaultNeverProduceAnOffer()
    {
        var row=Row("4.0");var backend=new Backend{Available=false,NativeVersion="4.0"};var probe=await Adapter(row,backend).PreparePlanAsync(Request(row),default);
        Assert.Equal(UpdatePlanProbeState.CompatibilityReviewRequired,probe.State);Assert.NotNull(probe.Compatibility);Assert.False(probe.Compatibility.CanExecute);Assert.Null(probe.Candidate);Assert.Null(probe.AlternativeTarget);
        Assert.False(probe.PreparationFailure!.Steps.Single().NativeUpdateAvailable);Assert.Equal("4.0",probe.PreparationFailure.Steps.Single().NativeDefault!.Version);Assert.Equal(0,backend.Applies);
    }
    [Fact] public async Task SoftwareReleaseCannotBeSilentlyConvertedIntoPackageVersion()
    {
        var row=Row("8.2.7.43009");var backend=new Backend{NativeVersion="8.2.7.43009"};
        var probe=await Adapter(row,backend).PreparePlanAsync(Request(row,"8.2.7",UpdateVersionKind.SoftwareProduct),default);
        Assert.Equal(UpdatePlanProbeState.NotApplicable,probe.State);Assert.Null(probe.Candidate);Assert.Equal(0,backend.Prepares);
    }
    [Fact] public async Task DifferentSupportedVersionIsAnAlternativeWithoutChangingTheGoal()
    {
        var row=NativeScanFixture.Available(Row("4.0"),"2.0");var request=Request(row);var backend=new Backend{NativeVersion="2.0"};
        var result=await new TieredUpdatePlanner([Adapter(row,backend)],new Clock()).PrepareAsync(request,default);
        Assert.Equal(UpdatePlanOutcome.NoEligibleRoute,result.Outcome);Assert.Null(result.Candidate);
        Assert.Equal("4.0",request.Goal.Version);Assert.Equal("2.0",Assert.Single(result.Alternatives).Goal.Version);Assert.Equal(0,backend.Applies);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public async Task RequiredSourceOrPackageTermsRemainExactAndUnaccepted(bool source)
    {
        var row=Row();var backend=new Backend{SourceTerms=source,PackageTerms=!source};
        var result=await new TieredUpdatePlanner([Adapter(row,backend)],new Clock()).PrepareAsync(Request(row),default);
        backend.Terms.Clear();
        Assert.Equal(UpdatePlanOutcome.RequiresConsent,result.Outcome);Assert.Null(result.Candidate);
        Assert.Equal(source?UpdatePlanConsentKind.Source:UpdatePlanConsentKind.Package,result.Consent!.Kind);
        Assert.Equal("Exact legal text.",Assert.Single(result.Consent.Terms).Text);Assert.Equal(0,backend.AcceptedTermCalls);Assert.Equal(0,backend.Applies);
    }
    [Theory][InlineData("copy")][InlineData("source")][InlineData("channel")][InlineData("product")]
    public async Task ChangedInputBindingStopsBeforeNativePreparation(string field)
    {
        var row=Row();var request=Request(row);
        if(field=="copy")request=new(request.Installed with{ProductCode="another-code"},request.Goal,request.Ownership);
        if(field=="product")request=new(request.Installed,request.Goal with{ProductId="another-product"},request.Ownership);
        if(field=="channel")request=new(request.Installed,request.Goal with{Channel="beta"},request.Ownership);
        if(field=="source")row=row with{Catalog=row.Catalog with{Latest=row.Catalog.Latest! with{SourceId="other"}}};
        var backend=new Backend();var probe=await Adapter(row,backend).PreparePlanAsync(request,default);
        Assert.Equal(UpdatePlanProbeState.Indeterminate,probe.State);Assert.Equal(0,backend.Prepares);Assert.Equal(0,backend.Applies);
    }
    [Theory][InlineData("scope")][InlineData("architecture")][InlineData("package")][InlineData("equal")]
    public async Task ChangedNativeFactsOrEqualVersionCannotBecomeEligible(string field)
    {
        var row=Row();var backend=new Backend();
        if(field=="scope")backend.FreshScope="user";if(field=="architecture")backend.FreshArchitecture="arm64";
        if(field=="package")backend.NativePackage="Other.App";if(field=="equal")backend.NativeVersion="1.0";
        var probe=await Adapter(row,backend).PreparePlanAsync(Request(row),default);
        Assert.Equal(UpdatePlanProbeState.Indeterminate,probe.State);Assert.Null(probe.Candidate);Assert.Equal(0,backend.Applies);
    }
    [Theory][InlineData(AppUpdatePreparationStage.SourceConnection,UpdatePlanProbeState.Failed)]
    [InlineData(AppUpdatePreparationStage.InstalledIdentity,UpdatePlanProbeState.Indeterminate)]
    public async Task SourceFailureAndUncertainIdentityHaveDifferentOutcomesWithDiagnostics(AppUpdatePreparationStage stage,UpdatePlanProbeState state)
    {
        var row=Row();var failure=AppUpdatePreparationFailure.FromException(new InvalidOperationException("Typed fixture"),stage);
        var backend=new Backend{Failure=failure};var probe=await Adapter(row,backend).PreparePlanAsync(Request(row),default);
        Assert.Equal(state,probe.State);Assert.Same(failure,probe.PreparationFailure);
        var result=await new TieredUpdatePlanner([Adapter(row,backend)],new Clock()).PrepareAsync(Request(row),default);
        Assert.Same(failure,result.Attempts.Single().PreparationFailure);Assert.Equal(0,backend.Applies);
    }
    [Fact] public async Task CancellationAfterPreparationReturnsNoAdvisoryOffer()
    {
        var row=Row();using var cancel=new CancellationTokenSource();var backend=new Backend{BeforeReturn=()=>cancel.Cancel()};
        await Assert.ThrowsAsync<OperationCanceledException>(()=>Adapter(row,backend).PreparePlanAsync(Request(row),cancel.Token));Assert.Equal(0,backend.Applies);
    }
    [Fact] public async Task PreCancelledPreparationCallsNoBackend()
    {
        var row=Row();using var cancel=new CancellationTokenSource();cancel.Cancel();var backend=new Backend();
        await Assert.ThrowsAsync<OperationCanceledException>(()=>Adapter(row,backend).PreparePlanAsync(Request(row),cancel.Token));Assert.Equal(0,backend.Prepares);
    }
    [Fact] public async Task PossiblePriorMutationStopsAllNativePreparation()
    {
        var row=Row();var original=Request(row);var request=new UpdatePlanningRequest(original.Installed,original.Goal,original.Ownership,UpdateAttemptState.MayHaveChangedInstallation);
        var backend=new Backend();var result=await new TieredUpdatePlanner([Adapter(row,backend)],new Clock()).PrepareAsync(request,default);
        Assert.Equal(UpdatePlanOutcome.ReconciliationRequired,result.Outcome);Assert.Equal(0,backend.Prepares);Assert.Equal(0,backend.Applies);
    }

    [Fact] public async Task UnmanagedOwnershipCannotCarryAnotherManagersPackageIdentity()
    {
        var row=Row();var baseline=Request(row);var request=new UpdatePlanningRequest(baseline.Installed,baseline.Goal,baseline.Ownership with{SourceId="foreign-source",PackageId="foreign-package"});
        var backend=new Backend();var probe=await Adapter(row,backend).PreparePlanAsync(request,default);
        Assert.Equal(UpdatePlanProbeState.Indeterminate,probe.State);Assert.Equal(0,backend.Prepares);
    }

    [Fact] public async Task AdvisoryScanApplicabilityNeverPreemptsTheNativeInstalledCheck()
    {
        var row=Row();row=row with{Catalog=row.Catalog with{Latest=row.Catalog.Latest! with{IsApplicable=false}}};
        var backend=new Backend();var probe=await Adapter(row,backend).PreparePlanAsync(Request(row),default);
        Assert.Equal(1,backend.Prepares);Assert.Equal(UpdatePlanProbeState.Eligible,probe.State);Assert.NotNull(probe.Candidate);Assert.Equal(0,backend.Applies);
    }
}
