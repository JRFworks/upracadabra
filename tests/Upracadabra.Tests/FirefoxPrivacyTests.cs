using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public class FirefoxPrivacyTests
{
 [Fact] public async Task GenericConfirmationCannotAuthorizeFirefox()
 {
  var coordinator=new AppUpdateCoordinator(new FirefoxVendorBackend(new FirefoxVendorExecutionTests.Environment(),FirefoxVendorExecutionTests.Metadata(new())));
  var review=await coordinator.PrepareAsync(FirefoxVendorExecutionTests.Row(),null,default);
  var error=await Assert.ThrowsAsync<InvalidOperationException>(()=>coordinator.ConfirmAsync(review,review.Fingerprint,new FirefoxVendorExecutionTests.Sink(),default));
  Assert.Contains("material effects",error.Message,StringComparison.OrdinalIgnoreCase);
 }
 [Fact] public async Task ConsentlessHelperRejectsBeforeExecution()
 {
  var env=new FirefoxVendorExecutionTests.Environment();var backend=new FirefoxVendorBackend(env,FirefoxVendorExecutionTests.Metadata(new()));var review=await backend.PrepareAsync(FirefoxVendorExecutionTests.Row(),null,default);
  var result=await backend.ApplyAuthorizedAsync(review,new FirefoxVendorExecutionTests.Sink(),default);
  Assert.False(result.VerifiedUpdated);Assert.Equal(0,env.Executions);
 }
 [Fact] public void NativeFirefoxWithoutProofCannotReview()
 {
  var row=NativeRow();Assert.False(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow));Assert.NotNull(row.Catalog.Latest);Assert.Contains("privacy",Upracadabra.App.RowPresentation.VersionTip(row),StringComparison.OrdinalIgnoreCase);
 }
 internal static AppRow NativeRow()
 {
  var row=FirefoxVendorExecutionTests.Row();var app=row.Installed with{Channel="",Architecture="x64",InstallerType="exe",FirefoxInstallation=null};
  var binding=new ProviderBinding("winget",ManifestResolver.PublicSourceId,"Mozilla.Firefox","",app.Identity,app.Scope,app.Architecture,app.ProductCode,app.PackageFamilyName){InstalledVersion=app.InstalledVersion};
  return row with{Installed=app,Catalog=row.Catalog with{VendorTarget=null,NativeBinding=binding}};
 }
 [Fact] public void FutureSemanticsDoNotInherit158()
 {
  var row=FirefoxVendorExecutionTests.Row();var obs=FirefoxVendorTests.Observation(row.Installed,DateTimeOffset.UtcNow) with{Version="159.0"};
  Assert.Null(FirefoxVendorPolicy.Select(row.Installed,row.Catalog,[obs],DateTimeOffset.UtcNow));
 }
 [Fact] public async Task LegacyStaticJournalRemainsReadOnlyAndCannotExecute()
 {
  var root=Path.Combine(Path.GetTempPath(),"Upracadabra-legacy-privacy-read-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
  var bytes=File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory,"Fixtures","legacy-firefox-completed.jsonl"));var path=Path.Combine(root,FileUpdateAttemptJournal.FileName);File.WriteAllBytes(path,bytes);
  var read=await new FileUpdateAttemptJournal(root).ReadAsync(default);var attempt=Assert.Single(read.Attempts);
  Assert.Equal(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","legacy-firefox-fingerprint.txt")),UpdatePlanningRequest.Fingerprint(attempt.Original));Assert.Equal(bytes,File.ReadAllBytes(path));
 }
 [Fact] public async Task Frozen0312DisclosureAndGrantStayReadableButCannotAuthorizeExecution()
 {
  var current=await FirefoxVendorExecutionTests.ReviewAsync();var oldReceipt=current.VendorReceipt! with{Disclosure=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","legacy-firefox-0312-disclosure.txt"))};
  Assert.True(oldReceipt.ValidHistorical(current.Row.Installed,DateTimeOffset.UtcNow));Assert.False(oldReceipt.Valid(current.Row.Installed,DateTimeOffset.UtcNow));
  var historic=current with{VendorReceipt=oldReceipt,InstallerSignature=FirefoxVendorPolicy.Fingerprint(oldReceipt),MaterialEffects=null,MaterialConsent=null};
  historic=historic with{FirefoxPrivacy=FirefoxPrivacyPolicy.Grant(historic,new(historic,FirefoxPrivacyPolicy.EffectsDigest(historic)),Guid.NewGuid(),historic.Fingerprint)};
  var json=System.Text.Json.JsonSerializer.Serialize(historic);Assert.DoesNotContain("MaterialEffects",json);Assert.DoesNotContain("MaterialConsent",json);
  var read=System.Text.Json.JsonSerializer.Deserialize<AppUpdateReview>(json)!;Assert.Equal(historic.Fingerprint,read.Fingerprint);Assert.Equal(historic.FirefoxPrivacy,read.FirefoxPrivacy);Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([read]));
  var record=FirefoxVendorBackend.CreateAttemptRecord(current);var target=record.Target with{VendorReceipt=oldReceipt};
  var directory=Path.Combine(Path.GetTempPath(),"Upracadabra-0312-read-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);var path=Path.Combine(directory,FileUpdateAttemptJournal.FileName);
  var attempt=new UpdateJournalAttempt(Guid.NewGuid(),current.Row.Installed,target,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,UpdateCompletionEvidence.NativeOperationCompleted);
  // A synthetic historical record is written only into this test's new temporary directory.
  File.WriteAllText(path,System.Text.Json.JsonSerializer.Serialize(new{Schema=1,Kind="begin",attempt.Id,Original=attempt.Original,Target=attempt.Target,At=DateTimeOffset.UtcNow})+"\n");var bytes=File.ReadAllBytes(path);var journal=await new FileUpdateAttemptJournal(directory).ReadAsync(default);Assert.Single(journal.Attempts);Assert.Equal(bytes,File.ReadAllBytes(path));
 }

}
