using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class NativeDurableBoundaryTests:IDisposable
{
 readonly string root=Path.Combine(Path.GetTempPath(),"Upracadabra-native-production-journal-"+Guid.NewGuid().ToString("N"));
 static readonly DateTimeOffset Now=new(2026,10,14,23,0,0,TimeSpan.Zero);
 sealed class Clock:TimeProvider{public override DateTimeOffset GetUtcNow()=>Now;}
 static UpdatePlanningRequest Request(string package="IrfanSkiljan.IrfanView")
 {
  var app=new InstalledApp("product:IrfanView64:machine","IrfanView 4.73 (64-bit)","Irfan Skiljan","4.73",null,"machine","",["WinGet installed catalog","Uninstall registry"])
  {ProductCode="IrfanView64",InstallerType="exe",IdentityEvidence=[new("registry","IrfanView64","IrfanView 4.73 (64-bit)","Irfan Skiljan","4.73","machine","64",PayloadRoot:@"C:\Program Files\IrfanView"),new("winget-arp",@"ARP\Machine\X64\IrfanView64","IrfanView 4.73 (64-bit)","Irfan Skiljan","4.73","machine")]};
  return new(app,new(package,"4.76","",ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage},new(UpdateOwnershipState.Unknown,UpdatePlanningRequest.Fingerprint(app),Now));
 }
 static UpdatePlanCandidate Target(UpdatePlanningRequest r)=>new("winget",r.SnapshotFingerprint,r.Goal,ManifestResolver.PublicSourceId,r.Goal.ProductId,r.Goal.Version,"4.73",r.Installed.Scope,r.Installed.Architecture,VersionRelation.Greater,UpdateExecutionAuthority.NativeInstalledBinding,Now);
 [Theory][InlineData("IrfanSkiljan.IrfanView")][InlineData("Notepad++.Notepad++")]
 public async Task PreparedNativeUnknownArchitectureTraversesRealJournalBeforeInertHandoff(string product)
 {
  var request=Request(product);var target=Target(request);var journal=new FileUpdateAttemptJournal(root,new Clock());Assert.Null(request.Installed.Architecture);var called=0;
  var result=await new UpdateAttemptCoordinator(journal).ExecuteAsync(request,target,async()=>{called++;var live=Assert.Single((await journal.ReadAsync(default)).Attempts);Assert.Null(live.Original.Architecture);Assert.Null(live.TerminalAt);return new(false,"Synthetic UAC cancel; no installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};},default);
  Assert.Equal(1,called);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.Equal(UpdateJournalState.Clear,(await journal.ReadAsync(default)).State);
 }
 [Fact] public async Task RefusedBeginOnAClearStoreNeverClaimsAnInstallerIsRunning()
 {
  var request=Request();var invalid=Target(request) with{SnapshotFingerprint="changed"};var journal=new FileUpdateAttemptJournal(root,new Clock());var called=false;
  var failure=await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>new UpdateAttemptCoordinator(journal).ExecuteAsync(request,invalid,()=>{called=true;throw new Xunit.Sdk.XunitException("No handoff");},default));
  Assert.False(called);Assert.Equal(UpdateJournalState.Clear,(await journal.ReadAsync(default)).State);Assert.Contains("No installer started",failure.Failure.Message,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("may still be running",failure.Failure.Message,StringComparison.OrdinalIgnoreCase);
 }

 [Theory][InlineData("view")][InlineData("malformed-native")][InlineData("conflicting-view")][InlineData("source")][InlineData("manager")][InlineData("unknown-text")]
 public async Task UnknownArchitectureDoesNotAdmitUnresolvedCopiesOrOtherExecutors(string variant)
 {
  var original=Request();var app=original.Installed;
  app=variant switch{"view"=>app with{IdentityEvidence=[app.IdentityEvidence[0] with{View=null}]},"malformed-native"=>app with{IdentityEvidence=[app.IdentityEvidence[1] with{Key=@"ARP\Machine\garbage\IrfanView64"}]},"conflicting-view"=>app with{IdentityEvidence=[app.IdentityEvidence[0],app.IdentityEvidence[1] with{Key=@"ARP\Machine\X86\IrfanView64"}]},"unknown-text"=>app with{Architecture="unknown"},_=>app};
  var request=new UpdatePlanningRequest(app,original.Goal,new(UpdateOwnershipState.Unknown,UpdatePlanningRequest.Fingerprint(app),Now));var target=Target(request);
  if(variant=="source")target=target with{SourceId="unproved-source"};if(variant=="manager")target=target with{AdapterId="chocolatey",ExecutionAuthority=UpdateExecutionAuthority.ExistingManagerOwnership};
  Assert.False((await new FileUpdateAttemptJournal(root,new Clock()).BeginAsync(request,target,default)).Recorded);Assert.False(Directory.Exists(root));
 }
 [Fact] public async Task NativeUnknownArchitecturePersistsAcrossInstancesAndRetainsGlobalUnknownCompletion()
 {
  var request=Request();var journal=new FileUpdateAttemptJournal(root,new Clock());Assert.True((await journal.BeginAsync(request,Target(request),default)).Recorded);
  var other=new FileUpdateAttemptJournal(root,new Clock());var read=await other.ReadAsync(default);Assert.Null(Assert.Single(read.Attempts).Original.Architecture);
  var unrelated=request.Installed with{Identity="other",ProductCode="other",IdentityEvidence=[request.Installed.IdentityEvidence[0] with{Key="other"}]};Assert.True(UpdateAttemptScopePolicy.Assess(read,unrelated).GlobalUncertainty);
 }

 sealed class Progress:IProgress<AppUpdateProgress>{public void Report(AppUpdateProgress p){}}
 sealed class BatchProgress:IProgress<BatchUpdateProgress>{public void Report(BatchUpdateProgress p){}}
 sealed class JournaledNativeFixture(FileUpdateAttemptJournal journal,bool success):IAppUpdateBackend
 {
  public int Handoffs;
  public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct)=>Task.FromResult(new AppUpdateReview(row,row.Installed.Publisher,[],[],false,DateTimeOffset.UtcNow){SelectionMode=NativeSelectionMode.NativeInstalledAwareV1,InstallerSignature="inert installed-aware fixture"});
  public async Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
  {
   var recorded=WinGetAppUpdateBackend.CreateAttemptRecord(review);
   return await new UpdateAttemptCoordinator(journal).ExecuteAsync(recorded.Request,recorded.Target,async()=>
   {Handoffs++;var live=Assert.Single((await new FileUpdateAttemptJournal(journalRoot!).ReadAsync(default)).Attempts);Assert.Null(live.Original.Architecture);Assert.Null(live.TerminalAt);
    return new(success,success?"Verified inert same-copy native outcome.":"Synthetic UAC cancellation; no installer started.",success?"Ok":"Cancelled"){CompletionEvidence=success?UpdateCompletionEvidence.NativeOperationCompleted:UpdateCompletionEvidence.NoMutation};},ct);
  }
  public string? journalRoot;
 }
 [Theory][InlineData(false,false)][InlineData(false,true)][InlineData(true,false)][InlineData(true,true)]
 public async Task SingleAndBatchNativeRouterUseTheRealProductionAttemptContractWithUnknownArchitecture(bool bulk,bool success)
 {
  var app=Request().Installed;var at=DateTimeOffset.UtcNow;var release=new ReleaseMetadata(ManifestResolver.PublicSourceId,"IrfanSkiljan.IrfanView","4.76","","unknown","unknown",null){Scope="machine",SourceUpdatedAt=at};
  var proof=new NativeUpdateTargetProof(release,release,app.Identity,app.InstalledVersion!,"4.73","machine",true,VersionRelation.Greater,at,at);
  var row=new AppRow(app,new(MatchConfidence.High,CheckOutcome.Success,release,VersionRelation.Greater,at,"Faithful native installed-aware review")
   {NativeTargetProof=proof,NativeBinding=new("winget",release.SourceId,release.PackageId,app.Channel,app.Identity,app.Scope,app.Architecture,app.ProductCode,null){InstalledVersion=app.InstalledVersion}},AppStatus.UpdateAvailable,false);
  row=NativeScanFixture.Available(row); // The issued native-review fixture includes its affirmative scan.
  var native=new JournaledNativeFixture(new FileUpdateAttemptJournal(root),success){journalRoot=root};var router=new AppUpdateBackendRouter([new("winget",ManifestResolver.PublicSourceId,native)]);
  if(bulk){var coordinator=new BatchUpdateCoordinator(router);var ready=await coordinator.PrepareAsync([row],default);Assert.Equal(1,ready.ReadyCount);var result=await coordinator.ConfirmAsync(ready,ready.CreateConfirmation(),new BatchProgress(),default);Assert.Equal(success?BatchItemDisposition.Updated:BatchItemDisposition.Cancelled,Assert.Single(result.Items).Disposition);}
  else{var coordinator=new AppUpdateCoordinator(router);var ready=await coordinator.PrepareAsync(row,null,default);var result=await coordinator.ConfirmAsync(ready,ready.Fingerprint,new Progress(),default);Assert.Equal(success,result.VerifiedUpdated);Assert.False(result.ReconciliationRequired);}
  Assert.Equal(1,native.Handoffs);Assert.Equal(UpdateJournalState.Clear,(await new FileUpdateAttemptJournal(root).ReadAsync(default)).State);
 }
 [Theory]
 [InlineData("X64")]
 [InlineData("X86")]
 [InlineData("machine")]
 [InlineData("publisher")]
 [InlineData("other-version")]
 [InlineData("different-key")]
 [InlineData("missing-winGet")]
 [InlineData("foreign-winGet")]
 [InlineData("another-winGet")]
 [InlineData("payload")]
 [InlineData("catalog")]
 [InlineData("scope")]
 [InlineData("wrong-product")]
 [InlineData("missing-channel")]
 [InlineData("non-native")]
 [InlineData("truncated")]
 public async Task SharedUserViewsRetainEveryWitnessAndRequireOneExactNativeRegistration(string variant)
 {
     var code = Guid.NewGuid().ToString("B").ToUpperInvariant();
     var scope = variant == "machine" ? "machine" : "user";
     var view = variant == "X86" ? "X86" : "X64";
     var key = $@"ARP\{(scope == "user" ? "User" : "Machine")}\{view}\{code}";
     const string publisher = "Example Tools", name = "Example Runtime", raw = "1.2.3150.0";
     var winGet = new InstalledIdentityEvidence("winget-arp", key, name, publisher, raw, scope);
     var first = new InstalledIdentityEvidence("registry", code, name, publisher, raw, scope, "32");
     var second = first with { View = "64" };
     second = variant switch
     {
         "publisher" => second with { Publisher = "Another company" },
         "other-version" => second with { Version = "1.0" },
         "different-key" => second with { Key = Guid.NewGuid().ToString("B") },
         "payload" => second with { PayloadRoot = "different" },
         "scope" => second with { Scope = "machine" },
         _ => second
     };
     var app = new InstalledApp($"product:{code}:{scope}", name, publisher, raw, null, scope,
         variant == "missing-channel" ? null : "", ["fixture"])
     {
         ProductCode = variant == "wrong-product" ? Guid.NewGuid().ToString("B") : code,
         InstallerType = "exe", CatalogPackageId = variant == "catalog" ? "Other" : key,
         ObservedVersions = [raw], IdentityEvidenceIncomplete = variant == "truncated",
         IdentityEvidence = variant switch
         {
             "missing-winGet" => [first, second],
             "another-winGet" => [winGet, first, second, winGet],
             "foreign-winGet" => [winGet with { Publisher = "Other" }, first, second],
             _ => [winGet, first, second]
         }
     };
     var request = new UpdatePlanningRequest(app, Request("Fixture.Runtime").Goal,
         new(UpdateOwnershipState.Unknown, UpdatePlanningRequest.Fingerprint(app), Now));
     var target = Target(request) with { InstalledProductVersion = "1.2.3" };
     if (variant == "non-native") target = target with { SourceId = "other" };
     var writer = new FileUpdateAttemptJournal(root, new Clock());
     var ready = FileUpdateAttemptJournal.CanRecordNative(request, target, Now);
     Assert.Equal(variant is "X86" or "X64", ready);
     Assert.False(FileUpdateAttemptJournal.CanRecordNative(request, target with { SnapshotFingerprint = "unbound" }, Now));
     Assert.False(FileUpdateAttemptJournal.CanRecordNative(request, target, Now.AddMinutes(6)));
     Assert.False(Directory.Exists(root));
     var started = await writer.BeginAsync(request, target, default);
     if (variant is not ("X86" or "X64"))
     {
         Assert.False(started.Recorded);
         Assert.False(Directory.Exists(root));
         return;
     }
     Assert.True(started.Recorded);
     var reopened = await new FileUpdateAttemptJournal(root, new Clock()).ReadAsync(default);
     var saved = Assert.Single(reopened.Attempts);
     Assert.Equal(app.IdentityEvidence, saved.Original.IdentityEvidence);
     Assert.Null(saved.Original.Architecture);
     Assert.True(UpdateAttemptScopePolicy.Assess(reopened, app).GlobalUncertainty);
     Assert.Equal(UpdateReconciliationState.InvalidEvidence,
         UpdateReconciliationPolicy.Assess(new(app, Now, Now), new([app], [], Now), Now).State);
 }

 static UpdatePlanningRequest MergedMsiRequest()
 {
  const string code="{01234567-89AB-CDEF-0123-456789ABCDEF}";
  var app=new InstalledApp($"product:{code}:machine","KeePassXC","KeePassXC Team","2.7.9",null,"machine","",["Uninstall registry","WinGet installed catalog","Reviewed Windows Installer family (machine, installed)"])
  {ProductCode=code,InstallerType="msi",IdentityEvidence=[new("registry",code,"KeePassXC","KeePassXC Team","2.7.9","machine","64"),new("winget-arp",@"ARP\Machine\X64\"+code,"KeePassXC","KeePassXC Team","2.7.9","machine"),new("msi",code,"KeePassXC","KeePassXC Team","2.7.9","machine",UpgradeCode:Upracadabra.Core.Providers.IndependentIdentityRules.KeePassUpgradeCode,ProductState:5)]};
  return new(app,new("KeePassXCTeam.KeePassXC","2.7.10","",ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage},new(UpdateOwnershipState.Unknown,UpdatePlanningRequest.Fingerprint(app),Now));
 }
 [Fact] public async Task MergedRegistryArpAndReviewedMsiWithUnknownArchitectureCrossTheRealDurableBoundary()
 {
  var request=MergedMsiRequest();var journal=new FileUpdateAttemptJournal(root,new Clock());var called=0;
  await new UpdateAttemptCoordinator(journal).ExecuteAsync(request,Target(request) with{InstalledProductVersion="2.7.9"},async()=>{called++;var recorded=Assert.Single((await journal.ReadAsync(default)).Attempts);Assert.Null(recorded.Original.Architecture);Assert.Equal(3,recorded.Original.IdentityEvidence.Count);return new(false,"Synthetic no-start","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};},default);
  Assert.Equal(1,called);Assert.Equal(UpdateJournalState.Clear,(await journal.ReadAsync(default)).State);
 }
 [Theory][InlineData("product")][InlineData("scope")][InlineData("version")][InlineData("state")][InlineData("family")][InlineData("name")][InlineData("publisher")][InlineData("no-registry")][InlineData("view")]
 public async Task ConflictingSupplementalMsiEvidenceCannotAdmitUnknownArchitecture(string variant)
 {
  var original=MergedMsiRequest();var evidence=original.Installed.IdentityEvidence.ToArray();var msi=evidence[2];
  evidence[2]=variant switch{"product"=>msi with{Key="{FFFFFFFF-89AB-CDEF-0123-456789ABCDEF}"},"scope"=>msi with{Scope="user"},"version"=>msi with{Version="1.0"},"state"=>msi with{ProductState=1},"family"=>msi with{UpgradeCode="{FFFFFFFF-89AB-CDEF-0123-456789ABCDEF}"},"name"=>msi with{Name="Other"},"publisher"=>msi with{Publisher="Other"},_=>msi};
  if(variant=="no-registry")evidence=[msi];if(variant=="view")evidence[1]=evidence[1] with{Key=evidence[1].Key.Replace("X64","X86",StringComparison.Ordinal)};
  var app=original.Installed with{IdentityEvidence=evidence};var request=new UpdatePlanningRequest(app,original.Goal,new(UpdateOwnershipState.Unknown,UpdatePlanningRequest.Fingerprint(app),Now));
  Assert.False((await new FileUpdateAttemptJournal(root,new Clock()).BeginAsync(request,Target(request) with{InstalledProductVersion="2.7.9"},default)).Recorded);Assert.False(Directory.Exists(root));
 }
 public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
