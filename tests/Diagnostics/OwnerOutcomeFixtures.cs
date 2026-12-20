using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows.AppUpdates;
namespace Upracadabra.App;
// Synthetic witnesses and completion only: no OS reader, HTTP or installer environment.
internal static class OwnerOutcomeFixtures
{
    // Opt-in only for native fixture scenarios that explicitly model a fresh available update.
    internal static AppRow NativeAvailable(AppRow row)
        =>row with{Catalog=row.Catalog with{InstalledCopy=NativeCopy(row.Installed,row.Catalog.Latest!)}};
    internal static InstalledCopyAssessment NativeCopy(InstalledApp app,ReleaseMetadata target)
    {
        var now=DateTimeOffset.UtcNow;var mapped=app.InstalledVersion!;
        return new(InstalledCopyState.Exact,app.Identity,target.SourceId,target.PackageId,mapped,mapped,mapped,"Synthetic installed-aware scan")
        {UpdateAssessment=new(UpdatePlanningRequest.Fingerprint(app),target.SourceId,target.PackageId,mapped,app.Scope??"user",app.Channel!,true,target,
            NumericReleaseVersion.Compare(target.Version,mapped),now,target.SourceUpdatedAt??now)
            {Installer=new(target.PackageId,target.Version,target.Channel,InstallerAccess.Standard),
             VersionComparisons=[new(target.Version,NumericReleaseVersion.Compare(mapped,target.Version))]}};
    }
    internal static AppUpdateReview VendorReview(FirefoxLauncherTelemetryState launcher=FirefoxLauncherTelemetryState.Enabled)
    {
        var now=DateTimeOffset.UtcNow;var hash=new string('A',64);
        var app=new InstalledApp("arp:fixture-firefox","Mozilla Firefox (x64 en-US)","Mozilla","145.0.2",null,"machine",null,["Synthetic registry and native inventory"])
        {ProductCode="Mozilla Firefox 145.0.2 (x64 en-US)",IdentityEvidence=[new("registry","Mozilla Firefox 145.0.2 (x64 en-US)","Mozilla Firefox (x64 en-US)","Mozilla","145.0.2","machine","64",PayloadRoot:@"C:\Program Files\Mozilla Firefox")]};
        app=app with{FirefoxInstallation=new(UpdatePlanningRequest.Fingerprint(app),@"C:\Program Files\Mozilla Firefox","fixture:1","fixture:2",hash,"145.0.2","x64","en-US",hash,hash,hash,"308046B0AF4A39CB",1,hash,hash){LauncherTelemetry=new(launcher,launcher)}};
        var binding=new ProviderBinding("mozilla","product-details.mozilla.org","firefox-stable",app.Channel,app.Identity,app.Scope,app.Architecture,app.ProductCode,app.PackageFamilyName){InstalledVersion=app.InstalledVersion,IndependentIdentity=true,InstalledName=app.Name,InstalledPublisher=app.Publisher,IdentityEvidence=app.IdentityEvidence,ReleaseChannel="stable"};
        var observation=new ReleaseObservation(binding,"158.0",VersionRelation.Unknown,ObservationState.Fresh,now,null,new(FirefoxVendorMetadata.VersionsUrl),new("https://www.firefox.com/en-US/download/all/desktop-release/"),"Synthetic official metadata");
        var catalog=new CatalogResult(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,"Mozilla.Firefox","157.0.1","","x64","exe",null),VersionRelation.Greater,now,"Synthetic native target") {Observations=[observation],DisplayLatest=observation};
        catalog=catalog with{VendorTarget=FirefoxVendorPolicy.Select(app,catalog,[observation],now)};
        var row=AppStatusEvaluator.Evaluate(app,catalog,now);var target=catalog.VendorTarget??throw new InvalidOperationException("Synthetic vendor proof was rejected.");
        var receipt=new FirefoxVendorReceipt(target,FirefoxVendorPolicy.ArtifactUrl(target.Version),123456,new string('A',128),now,FirefoxVendorPolicy.Recipe(app.FirefoxInstallation),FirefoxVendorPolicy.Disclosure(app.FirefoxInstallation));
        var review=new AppUpdateReview(row,"Mozilla Corporation",[],[],false,now){SelectionMode=NativeSelectionMode.FirefoxVendorReleaseV1,RequiresAdministratorApproval=true,VendorReceipt=receipt,MaterialEffects=FirefoxPrivacyPolicy.Effects(app.FirefoxInstallation),InstallerSignature=FirefoxVendorPolicy.Fingerprint(receipt)};
        FirefoxVendorBackend.RequirePreparedReview(review);return review;
    }
    internal static AppRow WrongCopy()
    {
        var now=DateTimeOffset.UtcNow;var reason="WinGet targets another installed copy (8.0.32). Use the official page for this registration.";
        var app=new InstalledApp("arp:fixture-runtime","Microsoft Windows Desktop Runtime - 8.0.6 (x64)","Microsoft Corporation","8.0.6.33720",null,"machine","",["Synthetic exact bundle registration"]){ProductCode="{942f6911-1a02-4186-8c4c-b27eb2b9733d}",InstallerType="exe"};
        var latest=new ReleaseMetadata(ManifestResolver.PublicSourceId,"Microsoft.DotNet.DesktopRuntime.8","8.0.33","","x64","exe",null);
        var binding=new ProviderBinding("winget",latest.SourceId,latest.PackageId,app.Channel,app.Identity,app.Scope,app.Architecture,app.ProductCode,null){InstalledVersion=app.InstalledVersion};
        var page=new Uri("https://dotnet.microsoft.com/en-us/download/dotnet/8.0");
        var observation=new ReleaseObservation(binding,latest.Version,VersionRelation.Greater,ObservationState.Fresh,now,null,null,page,reason);
        var catalog=new CatalogResult(MatchConfidence.High,CheckOutcome.Success,latest,VersionRelation.Greater,now,reason){NativeBinding=binding,DisplayLatest=observation,Observations=[observation],OfficialPageActions=[new(binding,page,now,reason)],InstalledCopy=new(InstalledCopyState.DifferentCopy,app.Identity,latest.SourceId,latest.PackageId,app.InstalledVersion,app.InstalledVersion,"8.0.32",reason),Link=new(DownloadKind.OfficialPage,page,reason)};
        return AppStatusEvaluator.Evaluate(app,catalog,now);
    }

    internal static async Task<(AppRow Row,AppUpdateResult Pending,DependencyRegistrationRecovery Recovery,Action Activate)> PendingAsync(string isolatedDirectory)
    {
        var now=DateTimeOffset.UtcNow;const string sid="S-1-5-21-fixture";
        var app=new InstalledApp("family:fixture-appinstaller:user","App Installer","Microsoft","1.29.379.0","x64","user","",["Synthetic OS registration"]){PackageFamilyName=UpdaterDependencyPolicy.Family,InstallerType="msix",IdentityEvidence=[new("msix",UpdaterDependencyPolicy.Family,UpdaterDependencyPolicy.Name,"Microsoft","1.29.379.0","user",PublisherIdentity:UpdaterDependencyPolicy.Publisher,FullName:"Microsoft.DesktopAppInstaller_1.29.379.0_x64__8wekyb3d8bbwe",Architecture:"x64")]};
        var row=AppStatusEvaluator.Evaluate(app,new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,UpdaterDependencyPolicy.Package,"1.29.380","","x64","msix",null),VersionRelation.Greater,now,"Synthetic dependency"),now);
        var review=new AppUpdateReview(row,"Microsoft",[],[],false,now);
        var journal=new FileUpdateAttemptJournal(isolatedDirectory);var reads=new NativeReadLifetime();var active=false;
        Task<IReadOnlyList<DependencyRegistration>> Registrations(UpdaterDependencyTarget t,CancellationToken c)=>Task.FromResult<IReadOnlyList<DependencyRegistration>>([new(sid,t.Family,t.Name,t.Publisher,t.Architecture,active?t.Version:"1.29.379.0",$"{t.Name}_{(active?t.Version:"1.29.379.0")}_x64__8wekyb3d8bbwe",true,false,true)]);
        var flow=new DependencyUpdateFlow(reads,()=>Task.CompletedTask,async(r,p,c)=>new(await NativeUpdateOperationRunner.RunAsync(_=>new(Task.FromResult(new NativeInstallOutcome("Ok",0,0)),()=>null,()=>{}),_=>throw new InvalidOperationException("No native verification in fixture."),p,c,deferVerification:true),true),Registrations,sid,1);
        var goal=new UpdateProductGoal(UpdaterDependencyPolicy.Package,"1.29.380","",ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage};
        var request=new UpdatePlanningRequest(app,goal,new(UpdateOwnershipState.Unknown,UpdatePlanningRequest.Fingerprint(app),now));
        var target=new UpdatePlanCandidate("winget",request.SnapshotFingerprint,goal,ManifestResolver.PublicSourceId,goal.ProductId,goal.Version,"1.29.379",app.Scope,app.Architecture,VersionRelation.Greater,UpdateExecutionAuthority.NativeInstalledBinding,now);
        var pending=await new UpdateAttemptCoordinator(journal).ExecuteAsync(request,target,()=>flow.ApplyAsync(review,new Progress<AppUpdateProgress>(),default),default);
        return(row,pending,new(journal,reads,Registrations,sid),()=>active=true);
    }
}
