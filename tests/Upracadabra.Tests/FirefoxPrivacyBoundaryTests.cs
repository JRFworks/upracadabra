using Microsoft.Win32;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public class FirefoxPrivacyBoundaryTests
{
 sealed class Harness:IAppUpdateBackend,IConfirmedUpdateBatchBackend,IMaterialEffectsGrantIssuer
 {
  public readonly FirefoxVendorExecutionTests.Environment Env=new();public readonly FirefoxVendorExecutionTests.Http Http=new();
  public readonly FirefoxVendorBackend Vendor;public int Scopes,Applies;public IReadOnlyList<AppUpdateReview> Members=[];ConfirmedUpdateBatch? batch;
  public Harness(){Vendor=new(Env,FirefoxVendorExecutionTests.Metadata(Http));}
  public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct)=>row.Catalog.VendorTarget is not null?Vendor.PrepareAsync(row,terms,ct):Task.FromResult(new AppUpdateReview(row,"Fixture",[],[],false,DateTimeOffset.UtcNow){SelectionMode=NativeSelectionMode.NativeInstalledAwareV1});
  public AppUpdateReview AuthorizeEffects(AppUpdateReview review,MaterialEffectsGrant grant)=>Vendor.AuthorizeEffects(review,grant);
  public IAsyncDisposable BeginConfirmedBatch(IReadOnlyList<AppUpdateReview> reviews){Scopes++;Members=reviews;batch=new(reviews);return EmptyUpdateBatchScope.Instance;}
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> p,CancellationToken ct){Applies++;var claim=batch!.Claim(review.Fingerprint);return review.VendorReceipt is null?Task.FromResult(new AppUpdateResult(true,"Inert native","Ok")):Vendor.ApplyAuthorizedAsync(claim,p,ct);}
 }
 sealed class Sink:IProgress<BatchUpdateProgress>{public void Report(BatchUpdateProgress value){}}
 sealed class Clock:TimeProvider{public DateTimeOffset Now=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>Now;}
 [Theory][InlineData(false)][InlineData(true)] public async Task MissingEffectsConsentRejectsWholeConfirmationBeforeAnyScope(bool mixed)
 {
  var h=new Harness();var c=new BatchUpdateCoordinator(h);var rows=mixed?new[]{FirefoxVendorExecutionTests.Row(),BatchElevationTests.Review().Row}:new[]{FirefoxVendorExecutionTests.Row()};
  var prepared=await c.PrepareAsync(rows,default);
#if STORE_PACKAGE
  Assert.Null(prepared.Items[0].Review);
  Assert.NotNull(prepared.Items[0].BlockedReason);
  Assert.Equal(mixed?1:0,prepared.ReadyCount);
#else
  await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(prepared,prepared.CreateConfirmation(),new Sink(),default));
#endif
  Assert.Equal(0,h.Scopes);Assert.Empty(h.Members);Assert.Equal(0,h.Env.Executions);Assert.Equal(0,h.Applies);
 }
 [Theory][InlineData("accepted")][InlineData("copied")][InlineData("digest")][InlineData("stale")][InlineData("state")][InlineData("task")][InlineData("target")]
 public async Task SingleChoiceBindsExactReviewAndCurrentFacts(string fault)
 {
  var h=new Harness();var clock=new Clock();var c=new AppUpdateCoordinator(h,clock);var row=FirefoxVendorExecutionTests.Row();clock.Now=DateTimeOffset.UtcNow;var review=await c.PrepareAsync(row,null,default);
  var choice=FirefoxVendorExecutionTests.Choice(review);if(fault=="copied")choice=choice with{DisplayedReview=review with{}};if(fault=="digest")choice=choice with{EffectsDigest=new('B',64)};
  if(fault=="stale")clock.Now+=TimeSpan.FromMinutes(6);if(fault=="state")h.Env.Proof=h.Env.Proof with{LauncherTelemetry=new(FirefoxLauncherTelemetryState.Disabled,FirefoxLauncherTelemetryState.Disabled)};
  if(fault=="task")h.Env.Proof=h.Env.Proof with{AgentTaskFingerprint=new('B',64)};if(fault=="target")h.Http.Version="159.0";
  if(fault=="accepted"){Assert.True((await c.ConfirmAsync(review,review.Fingerprint,new FirefoxVendorExecutionTests.Sink(),default,choice)).VerifiedUpdated);Assert.Equal(1,h.Env.Executions);await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(review,review.Fingerprint,new FirefoxVendorExecutionTests.Sink(),default,choice));}
  else{await Assert.ThrowsAnyAsync<Exception>(()=>c.ConfirmAsync(review,review.Fingerprint,new FirefoxVendorExecutionTests.Sink(),default,choice));Assert.Equal(0,h.Scopes);Assert.Equal(0,h.Env.Executions);}
  Assert.DoesNotContain(h.Http.Requests,x=>x.Method=="GET"&&x.Url.EndsWith(".exe",StringComparison.Ordinal));
 }
#if STORE_PACKAGE
 [Fact] public async Task AStoreQueueCannotStartTheMozillaInstallerOrRequestItsEffects()
 {
  var h=new Harness();
  var c=new BatchUpdateCoordinator(h);
  var p=await c.PrepareAsync([FirefoxVendorExecutionTests.Row(), BatchElevationTests.Review().Row], default);
  var result=await c.ConfirmAsync(p,p.CreateConfirmation(),new Sink(),default);
  Assert.Equal(1,result.AttemptedCount);
  Assert.Null(Assert.Single(h.Members).VendorReceipt);
  Assert.Equal(0,h.Env.Executions);
  Assert.Empty(h.Http.Requests);
 }
#else
 [Fact] public async Task MixedAcceptedGrantSurvivesSealedClaimAndCannotMoveToAnotherQueue()
 {
  var h=new Harness();var c=new BatchUpdateCoordinator(h);var p=await c.PrepareAsync([FirefoxVendorExecutionTests.Row(),BatchElevationTests.Review().Row],default);var item=p.Items[0];var choice=FirefoxVendorExecutionTests.Choice(item.Review!);
  var old=p; p=await c.PrepareAsync([FirefoxVendorExecutionTests.Row(),BatchElevationTests.Review().Row],default);
  await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(p,p.CreateConfirmation(),new Sink(),default,effectsConsents:new Dictionary<string,DisplayedEffectsConsent>{{p.Items[0].Key,choice}}));Assert.Equal(0,h.Env.Executions);
  p=await c.PrepareAsync([FirefoxVendorExecutionTests.Row(),BatchElevationTests.Review().Row],default);item=p.Items[0];
  var result=await c.ConfirmAsync(p,p.CreateConfirmation(),new Sink(),default,effectsConsents:new Dictionary<string,DisplayedEffectsConsent>{{item.Key,FirefoxVendorExecutionTests.Choice(item.Review!)}});
  Assert.Equal(2,result.AttemptedCount);Assert.Equal(1,h.Env.Executions);var granted=h.Members.Single(x=>x.VendorReceipt is not null);Assert.Equal(p.Fingerprint,granted.MaterialConsent!.QueueFingerprint);Assert.NotEqual(granted.CanonicalFingerprint,granted.Fingerprint);
 }
#endif
 [Theory][InlineData("missing")][InlineData("digest")][InlineData("member")][InlineData("review")][InlineData("nonce")][InlineData("recipe")][InlineData("effect")]
 public async Task HelperRejectsStrippedOrForgedGrantBeforeMetadataOrBody(string fault)
 {
  var review=await FirefoxVendorExecutionTests.ReviewAsync();var grant=review.MaterialConsent!;
  review=fault switch{"missing"=>review with{MaterialConsent=null},"digest"=>review with{MaterialConsent=grant with{EffectsDigest=new('B',64)}},"member"=>review with{MaterialConsent=grant with{MemberKey="other"}},"review"=>review with{MaterialConsent=grant with{ReviewFingerprint=new('B',64)}},"nonce"=>review with{MaterialConsent=grant with{ConfirmationId=Guid.Empty}},"recipe"=>review with{VendorReceipt=review.VendorReceipt! with{Recipe="/S"}},_=>review with{VendorReceipt=review.VendorReceipt! with{Disclosure="safe"}}};
  var h=new Harness();Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([review]));var result=await h.Vendor.ApplyAuthorizedAsync(review,new FirefoxVendorExecutionTests.Sink(),default);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.CompletionEvidence);Assert.Empty(h.Http.Requests);Assert.Equal(0,h.Env.Executions);
 }
 [Fact] public async Task CopiedGrantCannotBorrowRouterOrBackendIssuance()
 {
  var h=new Harness();var router=new AppUpdateBackendRouter([new(FirefoxVendorPolicy.Adapter,FirefoxVendorPolicy.Source,h.Vendor)]);var review=await router.PrepareAsync(FirefoxVendorExecutionTests.Row(),null,default);var grant=MaterialEffectsPolicy.Grant(review,FirefoxVendorExecutionTests.Choice(review),Guid.NewGuid(),review.Fingerprint);
  Assert.Throws<InvalidOperationException>(()=>router.AuthorizeEffects(review with{},grant));Assert.Throws<InvalidOperationException>(()=>h.Vendor.AuthorizeEffects(review with{},grant));
  var authorized=router.AuthorizeEffects(review,grant);Assert.Throws<InvalidOperationException>(()=>router.AuthorizeEffects(review,grant));await Assert.ThrowsAsync<InvalidOperationException>(()=>router.ApplyAsync(authorized with{},new FirefoxVendorExecutionTests.Sink(),default));Assert.Equal(0,h.Env.Executions);
 }
 [Theory][InlineData(0,RegistryValueKind.DWord,FirefoxLauncherTelemetryState.Disabled)][InlineData(1,RegistryValueKind.DWord,FirefoxLauncherTelemetryState.Enabled)]
 public void RawMirrorRequiresExactTypedState(object? value,RegistryValueKind? kind,FirefoxLauncherTelemetryState expected)=>Assert.Equal(expected,FirefoxInstallationReader.ParseLauncherTelemetry(value,kind));
 [Theory][InlineData(2,RegistryValueKind.DWord)][InlineData(-1,RegistryValueKind.DWord)][InlineData("0",RegistryValueKind.String)][InlineData(1,RegistryValueKind.QWord)][InlineData(null,RegistryValueKind.DWord)]
 public void UnknownMirrorTypeAndValuesFailClosed(object? value,RegistryValueKind? kind)=>Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.ParseLauncherTelemetry(value,kind));
 [Fact] public void ConflictingOrUnknownViewsFailClosed(){Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.RequireLauncherTelemetry(FirefoxLauncherTelemetryState.Disabled,FirefoxLauncherTelemetryState.Enabled));Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.RequireLauncherTelemetry((FirefoxLauncherTelemetryState)99,(FirefoxLauncherTelemetryState)99));}
 [Theory][InlineData(0)][InlineData(1)]public async Task RegistrationRecipeAndNarrowSuccessorRequireExpectedMirror(int registration)
 {
  var review=await FirefoxVendorExecutionTests.ReviewAsync();var original=review.Row.Installed.FirefoxInstallation! with{RegisterDefaultAgent=registration};Assert.Contains("/RegisterDefaultAgent="+(registration==1?"true":"false"),FirefoxVendorPolicy.Recipe(original));
  Assert.DoesNotContain("opt-in",FirefoxVendorPolicy.Disclosure(original));Assert.Contains("not personal consent",FirefoxVendorPolicy.Disclosure(original with{RegisterDefaultAgent=1}));
  var successor=FirefoxVendorExecutionTests.Successor(review);Assert.False(FirefoxSuccessorPolicy.Verify(review,new([successor.App],[],DateTimeOffset.UtcNow),successor.App,successor.Proof with{LauncherTelemetry=new(FirefoxLauncherTelemetryState.Disabled,FirefoxLauncherTelemetryState.Disabled)}));
 }
 [Theory][InlineData("equal")][InlineData("future")][InlineData("missing")]
 public async Task NativeAffectedFirefoxCannotBypassAtRouterOrBackend(string target)
 {
  var row=FirefoxPrivacyTests.NativeRow();row=row with{Catalog=row.Catalog with{Latest=row.Catalog.Latest! with{Version=target=="future"?"159.0":"158.0"}}};
  Assert.False(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow));var h=new Harness();var router=new AppUpdateBackendRouter([new("winget",ManifestResolver.PublicSourceId,h)]);
  var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>router.PrepareAsync(row,null,default));Assert.Contains("privacy",error.Message);await Assert.ThrowsAnyAsync<Exception>(()=>new WinGetAppUpdateBackend().PrepareAsync(row,null,default));Assert.Equal(0,h.Applies);Assert.Equal("158.0",row.Catalog.DisplayLatest!.Version);
 }
 [Fact]public async Task CopiedGrantCannotEnterAnotherBatchNonce()
 {var review=await FirefoxVendorExecutionTests.ReviewAsync();Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([review],id:Guid.NewGuid()));}
 [Fact]public void NativeFirefoxCannotEnterSealedBatch()
 {var review=BatchElevationTests.Review() with{Row=FirefoxPrivacyTests.NativeRow()};Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([review]));}
 [Fact]public async Task AbsentPrivacyProofFailsBeforeMetadata()
 {var row=FirefoxVendorExecutionTests.Row();var app=row.Installed with{FirefoxInstallation=row.Installed.FirefoxInstallation! with{LauncherTelemetry=null}};var target=row.Catalog.VendorTarget! with{OriginalFingerprint=UpdatePlanningRequest.Fingerprint(app),ProofFingerprint=FirefoxVendorPolicy.Fingerprint(app.FirefoxInstallation)};row=row with{Installed=app,Catalog=row.Catalog with{VendorTarget=target}};var http=new FirefoxVendorExecutionTests.Http();var env=new FirefoxVendorExecutionTests.Environment{Proof=app.FirefoxInstallation!};await Assert.ThrowsAsync<InvalidOperationException>(()=>new FirefoxVendorBackend(env,FirefoxVendorExecutionTests.Metadata(http)).PrepareAsync(row,null,default));Assert.Empty(http.Requests);}
 [Fact]public void EqualNativeAndOfficial158StillSelectsReviewedVendorRoute(){var row=FirefoxVendorExecutionTests.Row();Assert.NotNull(FirefoxVendorPolicy.Select(row.Installed,row.Catalog with{Latest=row.Catalog.Latest! with{Version="158.0"}},row.Catalog.Observations,DateTimeOffset.UtcNow));}
}
