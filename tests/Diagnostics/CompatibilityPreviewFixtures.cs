using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
namespace Upracadabra.App;
// Neutral synthetic input for explicitly invoked native validation only. No discovery,
// installer, browser activation, or product-name rules exist in this fixture.
internal static class CompatibilityPreviewFixtures
{
    internal static CompatibilityDecision Decision()=>Scenarios()[0];
    internal static IReadOnlyList<CompatibilityDecision> Scenarios()
    {
        var now=DateTimeOffset.UtcNow;var results=new List<CompatibilityDecision>();
        foreach(var scenario in new[]{"installer","architecture","format-and-features","unknown-impact"})
        {
            var name=scenario switch{"installer"=>"CanvasCraft","architecture"=>"VectorNest","format-and-features"=>"NoteSmith",_=>"PaperHarbor"};
            var app=new InstalledApp($"fixture-{scenario}",name,"Illustrative publisher","1.0","x64","machine","stable",["synthetic preview"]){ProductCode=$"fixture-{scenario}-code",InstallerType=scenario=="installer"?"inno":"msi"};
            var target=new ReleaseMetadata(ManifestResolver.PublicSourceId,$"Fixture.{scenario}","2.0","stable",scenario=="architecture"?"arm64":"x64","wix",null){Scope="machine",SourceUpdatedAt=now};
            var binding=new ProviderBinding("winget",target.SourceId,target.PackageId,app.Channel,app.Identity,app.Scope,app.Architecture,app.ProductCode,null){InstalledVersion=app.InstalledVersion};
            var row=new AppRow(app,new(MatchConfidence.High,CheckOutcome.Success,target,VersionRelation.Greater,now,"Exact synthetic package metadata"){NativeBinding=binding,ProductPage=new("https://publisher.example/product")},AppStatus.UpdateAvailable,false);
            var goal=new UpdateProductGoal($"fixture-{scenario}",target.Version,target.Channel,ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage};
            var failure=new AppUpdatePreparationFailure(AppUpdatePreparationStage.NativeApplicability,"Synthetic refusal","No live API was called.",UpdateErrorOrigin.ManagedPolicy,null,null,[new(AppUpdatePreparationStage.NativeApplicability,now,"Synthetic native applicability",true,NativeUpdateAvailable:false,NativeDefault:target)]);
            var notices=new List<CompatibilityNotice>();
            if(scenario=="format-and-features")
            {
                var official=new Uri("https://publisher.example/product");var source=new Uri("https://publisher.example/releases/2.0/compatibility");
                var vendor=binding with{ProviderId="official-fixture",SourceId="official-json",ReleaseChannel="stable"};
                var observation=new ReleaseObservation(vendor,"2.0",VersionRelation.Greater,ObservationState.Fresh,now,null,source,official,"Supported structured synthetic vendor metadata");
                row=row with{Catalog=row.Catalog with{Observations=[observation],OfficialPageActions=[new(vendor,official,now,"Synthetic authoritative origin")]}};
                notices.Add(new(vendor,"2.0","stable",CompatibilityImpactKind.ProjectFormat,"The new project format cannot be saved for the earlier version.",source,official,now));
                notices.Add(new(vendor,"2.0","stable",CompatibilityImpactKind.FeatureAvailability,"Legacy extensions are unavailable in the new version.",source,official,now));
            }
            results.Add(new CompatibilityDecisionPolicy(["official-fixture"]).Assess(row,goal,failure,notices,now)!);
        }
        return results.AsReadOnly();
    }
}
