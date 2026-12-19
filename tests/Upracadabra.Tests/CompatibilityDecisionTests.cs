using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Xunit;
namespace Upracadabra.Tests;
public sealed class CompatibilityDecisionTests
{
    private static readonly DateTimeOffset Now=new(2026,10,14,12,0,0,TimeSpan.Zero);
    private static AppRow Row(string name="CanvasCraft",string installer="inno",string targetInstaller="wix")
    {
        var app=new InstalledApp("fixture-copy",name,"Fixture publisher","1.0","x64","machine","stable",["fixture"]){ProductCode="fixture-code",InstallerType=installer};
        var target=new ReleaseMetadata(ManifestResolver.PublicSourceId,"Fixture.Product","2.0","stable","x64",targetInstaller,null){Scope="machine",SourceUpdatedAt=Now};
        return new(app,new(MatchConfidence.High,CheckOutcome.Success,target,VersionRelation.Greater,Now,"Exact fixture")
            {NativeBinding=new("winget",target.SourceId,target.PackageId,app.Channel,app.Identity,app.Scope,app.Architecture,app.ProductCode,null){InstalledVersion=app.InstalledVersion},ProductPage=new("https://publisher.example/product")},AppStatus.UpdateAvailable,false);
    }
    private static UpdateProductGoal Goal(AppRow row)=>new("fixture-product",row.Catalog.Latest!.Version,row.Catalog.Latest.Channel,ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage};
    private static AppUpdatePreparationFailure Refusal(AppRow row)=>new(AppUpdatePreparationStage.NativeApplicability,"Cannot prepare","Fixture refusal",UpdateErrorOrigin.Native,null,null,
        [new(AppUpdatePreparationStage.NativeApplicability,Now,"Native applicability",true,NativeUpdateAvailable:false,NativeDefault:row.Catalog.Latest)]);
    private static CompatibilityDecision? Assess(AppRow row,AppUpdatePreparationFailure? failure=null)=>new CompatibilityDecisionPolicy().Assess(row,Goal(row),failure,[],Now);
    [Fact] public void InstallerTransitionAndNativeRefusalProduceEvidenceWithoutExecutionAuthority()
    {
        var row=Row();var decision=Assert.IsType<CompatibilityDecision>(Assess(row,Refusal(row)));
        Assert.Equal("CanvasCraft",decision.AppName);Assert.Contains(decision.TechnicalIssues,x=>x.Kind==CompatibilityIssueKind.InstallerTechnology);
        Assert.Equal(CompatibilityImpactCoverage.Unknown,decision.ImpactCoverage);Assert.Empty(decision.HumanImpacts);Assert.False(decision.CanExecute);
        Assert.Equal(UpdatePlanningRequest.Fingerprint(row.Installed),decision.SnapshotFingerprint);Assert.True(decision.Binds(row,Goal(row),Now));
        var display=CompatibilityDecisionPresentation.Create(decision);Assert.Contains("unknown",display.ImpactText,StringComparison.OrdinalIgnoreCase);Assert.Equal("Keep 1.0",display.KeepLabel);
    }
    [Theory][InlineData("architecture")][InlineData("scope")][InlineData("channel")]
    public void DifferentTechnicalScenariosUseTheSameDecisionContract(string field)
    {
        var row=Row("VectorNest","msi","wix");var target=row.Catalog.Latest!;
        target=field switch{"architecture"=>target with{Architecture="arm64"},"scope"=>target with{Scope="user"},_=>target with{Channel="beta"}};
        row=row with{Catalog=row.Catalog with{Latest=target}};var goal=Goal(row);
        var decision=new CompatibilityDecisionPolicy().Assess(row,goal,Refusal(row),[],Now)!;
        Assert.Single(decision.TechnicalIssues,x=>x.Kind!=CompatibilityIssueKind.NativeApplicability);Assert.False(decision.CanExecute);
        Assert.DoesNotContain(decision.TechnicalIssues,x=>x.Kind==CompatibilityIssueKind.InstallerTechnology);
    }
    [Fact] public void AFieldDifferenceAloneDoesNotInventAnUnsupportedUpgrade()
        =>Assert.Null(Assess(Row()));
    [Theory][InlineData("unknown")][InlineData("neutral")]
    public void UnknownOrNeutralArchitectureDoesNotInventAMismatch(string architecture)
    {
        var row=Row("PaperHarbor","msi","wix");row=row with{Catalog=row.Catalog with{Latest=row.Catalog.Latest! with{Architecture=architecture}}};
        var decision=Assess(row,Refusal(row))!;Assert.Single(decision.TechnicalIssues);Assert.Equal(CompatibilityIssueKind.NativeApplicability,decision.TechnicalIssues[0].Kind);
    }
    [Theory][InlineData("stale")][InlineData("copy")][InlineData("target")][InlineData("future")][InlineData("false-stage")]
    public void UnboundOrExpiredNativeEvidenceCannotCreateAConfidentDecision(string change)
    {
        var row=Row();var failure=Refusal(row);var step=failure.Steps.Single();
        if(change=="stale")step=step with{At=Now.AddMinutes(-6)};if(change=="future")step=step with{At=Now.AddSeconds(1)};
        if(change=="target")step=step with{NativeDefault=step.NativeDefault! with{Version="9.0"}};
        if(change=="copy")row=row with{Installed=row.Installed with{ProductCode="different"}};
        if(change=="false-stage")failure=failure with{Stage=AppUpdatePreparationStage.SourceConnection};
        failure=failure with{Steps=[step]};Assert.Null(Assess(row,failure));
    }
    private static (AppRow Row,CompatibilityNotice Notice) NoticeFixture()
    {
        var row=Row("NoteSmith");var app=row.Installed;
        var binding=new ProviderBinding("official-fixture","official-json","Fixture.Product",app.Channel,app.Identity,app.Scope,app.Architecture,app.ProductCode,null){InstalledVersion=app.InstalledVersion,ReleaseChannel="stable"};
        var source=new Uri("https://publisher.example/releases/2.0/compatibility");var official=new Uri("https://publisher.example/product");
        var observation=new ReleaseObservation(binding,"2.0",VersionRelation.Greater,ObservationState.Fresh,Now,null,source,official,"Supported structured vendor fixture");
        row=row with{Catalog=row.Catalog with{Observations=[observation],OfficialPageActions=[new(binding,official,Now,"Verified vendor origin")]}};
        return(row,new(binding,"2.0","stable",CompatibilityImpactKind.ProjectFormat,"Converted projects cannot be saved in the earlier format.",source,official,Now));
    }
    [Fact] public void SupportedAuthoritativeReleaseMetadataPopulatesAHumanImpactForAnotherProduct()
    {
        var (row,notice)=NoticeFixture();var notices=new List<CompatibilityNotice>{notice};
        var decision=new CompatibilityDecisionPolicy(["official-fixture"]).Assess(row,Goal(row),Refusal(row),notices,Now)!;notices.Clear();
        Assert.Equal(CompatibilityImpactCoverage.Available,decision.ImpactCoverage);Assert.Equal(notice.Summary,Assert.Single(decision.HumanImpacts).Summary);
        Assert.Equal(notice.SourceUri,decision.HumanImpacts[0].SourceUri);Assert.Contains("NoteSmith",CompatibilityDecisionPresentation.Create(decision).Heading);
    }
    [Theory][InlineData("unregistered")][InlineData("version")][InlineData("channel")][InlineData("copy")][InlineData("stale")][InlineData("origin")][InlineData("url")][InlineData("empty")]
    public void UnsupportedHumanImpactEvidenceIsUnknownRatherThanConfidentCopy(string change)
    {
        var (row,notice)=NoticeFixture();notice=change switch{
            "version"=>notice with{TargetVersion="3.0"},"channel"=>notice with{TargetChannel="beta"},"copy"=>notice with{Binding=notice.Binding with{ProductCode="another"}},
            "stale"=>notice with{CheckedAt=Now.AddHours(-7)},"origin"=>notice with{SourceUri=new("https://community.example/details")},
            "url"=>notice with{SourceUri=new("https://publisher.example/package.exe")},"empty"=>notice with{Summary=" "},_=>notice};
        var policy=new CompatibilityDecisionPolicy(change=="unregistered"?[]:["official-fixture"]);
        var decision=policy.Assess(row,Goal(row),Refusal(row),[notice],Now)!;
        Assert.Empty(decision.HumanImpacts);Assert.Equal(CompatibilityImpactCoverage.Unknown,decision.ImpactCoverage);
    }
    [Fact] public void ADecisionExpiresAndCannotBindAChangedInstalledCopy()
    {
        var row=Row();var decision=Assess(row,Refusal(row))!;
        Assert.False(decision.Binds(row,Goal(row),Now.AddMinutes(6)));
        Assert.False(decision.Binds(row with{Installed=row.Installed with{InstalledVersion="2.0"}},Goal(row),Now));
    }

    [Theory][InlineData(false)][InlineData(true)]
    public void AdvisoryApplicabilityCannotInventARefusalOrReclassifyAnUnrelatedFailure(bool sourceFailure)
    {
        var row=Row();row=row with{Catalog=row.Catalog with{Latest=row.Catalog.Latest! with{IsApplicable=false}}};
        var failure=sourceFailure?Refusal(row) with{Stage=AppUpdatePreparationStage.SourceConnection}:null;
        Assert.Null(Assess(row,failure));
    }
}
