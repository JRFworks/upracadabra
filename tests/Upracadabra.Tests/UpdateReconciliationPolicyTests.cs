using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;
using Xunit;
namespace Upracadabra.Tests;
public sealed class UpdateReconciliationPolicyTests
{
    private static readonly DateTimeOffset Now=new(2026,10,14,20,0,0,TimeSpan.Zero);
    private static InstalledApp Original=>new("copy-key","CanvasCraft","Fixture publisher","1.0","x64","machine","stable",["synthetic"])
    { ProductCode="copy-code",InstallerType="inno",IdentityEvidence=[new("registry","copy-key","CanvasCraft","Fixture publisher","1.0","machine","64")] };
    private static UpdateReconciliationRequest Request(InstalledApp? app=null)=>new(app??Original,Now.AddMinutes(-2),Now.AddMinutes(-1));
    private static InventorySnapshot Inventory(params InstalledApp[] rows)=>new(rows,[],Now);
    private static UpdateReconciliationAssessment Check(UpdateReconciliationRequest request,InventorySnapshot? inventory)
    {
        var result=UpdateReconciliationPolicy.Assess(request,inventory,Now);
        Assert.False(result.CanResumeRouting);Assert.False(result.CanDeclareUpdated);Assert.False(string.IsNullOrWhiteSpace(result.Reason));return result;
    }
    [Fact] public void UnchangedRegistrationCannotProveHealthOrAuthorizeFallback()
    {
        var result=Check(Request(),Inventory(Original));
        Assert.Equal(UpdateReconciliationState.RegistrationUnchanged,result.State);Assert.Equal("1.0",result.ObservedVersion);
    }
    [Fact] public void NewVersionIsAnObservationNotVerifiedUpdate()
    {
        var current=Original with{InstalledVersion="2.0",IdentityEvidence=[Original.IdentityEvidence[0] with{Version="2.0"}]};
        var result=Check(Request(),Inventory(current));Assert.Equal(UpdateReconciliationState.RegistrationChanged,result.State);Assert.Equal("2.0",result.ObservedVersion);
    }
    [Theory][InlineData("name")][InlineData("publisher")][InlineData("installer")][InlineData("origin")]
    public void ChangedCollectedFactsAreNotAnUnchangedRegistration(string field)
    {
        var current=field switch{"name"=>Original with{Name="New name"},"publisher"=>Original with{Publisher="New publisher"},
            "installer"=>Original with{InstallerType="msi"},_=>Original with{Origins=["another collector"]}};
        Assert.Equal(UpdateReconciliationState.RegistrationChanged,Check(Request(),Inventory(current)).State);
    }
    [Fact] public void UnknownOperationLifetimeOutranksEvenMissingInventory()
        =>Assert.Equal(UpdateReconciliationState.OperationUnresolved,Check(new(Original,Now.AddMinutes(-2),null),null).State);
    [Theory][InlineData("future-start")][InlineData("future-end")][InlineData("reversed")][InlineData("default")]
    public void InvalidOperationTimesNeverAdmitObservation(string field)
    {
        var request=field switch{"future-start"=>new(Original,Now.AddSeconds(1),Now.AddSeconds(2)),
            "future-end"=>new(Original,Now.AddMinutes(-2),Now.AddSeconds(1)),"reversed"=>new(Original,Now.AddMinutes(-1),Now.AddMinutes(-2)),
            _=>new UpdateReconciliationRequest(Original,default,Now.AddMinutes(-1))};
        Assert.Equal(UpdateReconciliationState.InvalidEvidence,Check(request,Inventory(Original)).State);
    }
    [Theory][InlineData("before-terminal")][InlineData("stale")][InlineData("future")][InlineData("warning")][InlineData("null")][InlineData("null-rows")][InlineData("null-warnings")][InlineData("null-row")][InlineData("too-many")]
    public void IncompleteOrUnusableInventoryNeverMeansOriginalMissing(string field)
    {
        InventorySnapshot? inventory=field switch{
            "before-terminal"=>Inventory() with{ObservedAt=Now.AddMinutes(-2)},"stale"=>Inventory() with{ObservedAt=Now.AddMinutes(-6)},
            "future"=>Inventory() with{ObservedAt=Now.AddSeconds(1)},"warning"=>Inventory() with{CoverageWarnings=["Synthetic unavailable view"]},
            "null"=>null,"null-rows"=>Inventory() with{Apps=null!},"null-warnings"=>Inventory() with{CoverageWarnings=null!},
            "null-row"=>Inventory(null!),_=>Inventory(Enumerable.Repeat(Original,10001).ToArray())};
        var request=field=="stale"?new(Original,Now.AddMinutes(-9),Now.AddMinutes(-8)):Request();
        Assert.Equal(UpdateReconciliationState.FreshInventoryRequired,Check(request,inventory).State);
    }
    [Fact] public void SameDisplayNameOfAnotherRegistrationIsNotAdopted()
    {
        var other=Original with{Identity="another-key",ProductCode="another-code",IdentityEvidence=[Original.IdentityEvidence[0] with{Key="another-key"}]};
        Assert.Equal(UpdateReconciliationState.RegistrationMissing,Check(Request(),Inventory(other)).State);
    }
    [Fact] public void DuplicateRegistrationRemainsAmbiguous()
        =>Assert.Equal(UpdateReconciliationState.AmbiguousRegistration,Check(Request(),Inventory(Original,Original)).State);
    [Theory][InlineData("product-code")][InlineData("family")][InlineData("channel")][InlineData("conflict")][InlineData("incomplete")]
    public void MatchingDiscriminatorDoesNotSubstituteForCopyEvidence(string field)
    {
        var current=field switch{"product-code"=>Original with{ProductCode="replacement-code"},"family"=>Original with{PackageFamilyName="unexpected-family"},
            "channel"=>Original with{Channel="beta"},"conflict"=>Original with{ConflictingVersions=true},_=>Original with{IdentityEvidenceIncomplete=true}};
        Assert.Equal(UpdateReconciliationState.AmbiguousRegistration,Check(Request(),Inventory(current)).State);
    }
    [Theory][InlineData("scope")][InlineData("architecture")][InlineData("registry-view")]
    public void AnotherScopeArchitectureOrViewIsNotTheOriginalDiscriminator(string field)
    {
        var current=field switch{"scope"=>Original with{Scope="user",IdentityEvidence=[Original.IdentityEvidence[0] with{Scope="user"}]},"architecture"=>Original with{Architecture="arm64"},
            _=>Original with{IdentityEvidence=[Original.IdentityEvidence[0] with{View="32"}]}};
        Assert.Equal(UpdateReconciliationState.RegistrationMissing,Check(Request(),Inventory(current)).State);
    }
    [Theory][InlineData("no-witness")][InlineData("no-native-id")][InlineData("unknown-version")][InlineData("unknown-architecture")][InlineData("conflicted-channel")]
    public void InadequateOriginalEvidenceNeverUsesDisplayName(string field)
    {
        var original=field switch{"no-witness"=>Original with{IdentityEvidence=[]},"no-native-id"=>Original with{ProductCode=null},
            "unknown-version"=>Original with{InstalledVersion="unknown"},"unknown-architecture"=>Original with{Architecture=null},
            _=>Original with{ObservedChannels=["beta"]}};
        Assert.Equal(UpdateReconciliationState.InvalidEvidence,Check(Request(original),Inventory(Original)).State);
    }
    [Theory]
    [InlineData("witnesses",false)][InlineData("witnesses",true)]
    [InlineData("architecture",false)][InlineData("architecture",true)]
    [InlineData("scope",false)][InlineData("scope",true)]
    [InlineData("view",false)][InlineData("view",true)]
    public void LostDiscriminatorEvidenceNeverBecomesAbsenceOrUnchanged(string field,bool includesCompleteRow)
    {
        var partial=field switch{
            "witnesses"=>Original with{IdentityEvidence=[],IdentityEvidenceIncomplete=true},
            "architecture"=>Original with{Architecture=null},"scope"=>Original with{Scope=null},
            _=>Original with{IdentityEvidence=[Original.IdentityEvidence[0] with{View=null}]}};
        var snapshot=includesCompleteRow?Inventory(Original,partial):Inventory(partial);
        var result=Check(Request(),snapshot);
        Assert.Equal(UpdateReconciliationState.FreshInventoryRequired,result.State);Assert.Null(result.ObservedVersion);
    }
    [Fact] public void LostWitnessesWithAChangedCollectorIdentityStillRequireFreshEvidence()
    {
        var partial=Original with{Identity="another-collector-id",IdentityEvidence=[],IdentityEvidenceIncomplete=true};
        Assert.Equal(UpdateReconciliationState.FreshInventoryRequired,Check(Request(),Inventory(partial)).State);
    }
    [Fact] public void AnUnrelatedPartialRecordDoesNotUseNameAsCorrelation()
    {
        var other=Original with{Identity="another-id",ProductCode="another-code",Architecture=null,IdentityEvidence=[],IdentityEvidenceIncomplete=true};
        Assert.Equal(UpdateReconciliationState.RegistrationMissing,Check(Request(),Inventory(other)).State);
    }
    [Fact] public void CancellationNeverReturnsRoutingOrSuccessPermission()
    {
        using var cancel=new CancellationTokenSource();cancel.Cancel();
        Assert.Throws<OperationCanceledException>(()=>UpdateReconciliationPolicy.Assess(Request(),Inventory(Original),Now,cancel.Token));
    }
    [Fact] public void RequestFreezesMutableCollections()
    {
        var origins=new List<string>{"synthetic"};var versions=new List<string?>{"1.0"};var original=Original with{Origins=origins,ObservedVersions=versions};
        var request=Request(original);origins[0]="mutated";versions[0]="9.0";
        var inventory=Inventory(Original with{ObservedVersions=["1.0"]});var result=Check(request,inventory);
        Assert.Equal(UpdateReconciliationState.RegistrationUnchanged,result.State);Assert.Equal("synthetic",request.Original.Origins.Single());
    }
}
