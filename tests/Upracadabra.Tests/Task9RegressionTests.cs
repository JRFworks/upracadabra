using Upracadabra.Platform.Windows.AppUpdates;
using System.Text.Json;
using Upracadabra.App;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public sealed class Task9RegressionTests
{
 [Fact] public void LegacyExactRowWithoutInstalledAwareAvailabilityCannotOfferUpdate()
 {
  var row=BatchElevationTests.Review().Row;row=row with{Catalog=row.Catalog with{InstalledCopy=null}};
  Assert.False(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow));
 }
 [Theory]
 [InlineData(FirefoxLauncherTelemetryState.Enabled,0)] [InlineData(FirefoxLauncherTelemetryState.Enabled,1)]
 [InlineData(FirefoxLauncherTelemetryState.Disabled,0)] [InlineData(FirefoxLauncherTelemetryState.Disabled,1)]
 [InlineData(FirefoxLauncherTelemetryState.Absent,0)] [InlineData(FirefoxLauncherTelemetryState.Absent,1)]
 public void MainEffectsDescribeTheObservedStateAndIndependentInstallerSend(FirefoxLauncherTelemetryState state,int registration)
 {
  var proof=FirefoxVendorExecutionTests.Row().Installed.FirefoxInstallation! with{LauncherTelemetry=new(state,state),RegisterDefaultAgent=registration};
  var expected=state==FirefoxLauncherTelemetryState.Enabled
    ? "Firefox's installer may send update and computer details to Mozilla, even if data sharing is off in Firefox."+(registration==1?" It may also reset Firefox's existing background-check schedule.":"")
    : registration==0?"This update turns on a Firefox data-sharing setting. The installer may also send update and computer details to Mozilla, even if data sharing is off in Firefox."
    : "This update turns on a Firefox data-sharing setting and may reset its existing background-check schedule. The installer may also send update and computer details to Mozilla, even if data sharing is off in Firefox.";
  var effects=FirefoxPrivacyPolicy.Effects(proof);Assert.Equal(expected,effects.Summary);
  Assert.Contains("The installer separately runs cleanup using a temporary Firefox profile.",effects.Details);
  Assert.Contains(state switch {FirefoxLauncherTelemetryState.Enabled=>"already On; the installer writes On again",FirefoxLauncherTelemetryState.Disabled=>"currently Off; the installer turns it On",_=>"no recorded launcher telemetry value; the installer creates it as On"},effects.Details);
  if(registration==1)Assert.Contains("current schedule and other task customizations may be replaced",effects.Details);
 }

 [Theory]
 [InlineData("false")] [InlineData("unknown")] [InlineData("missing")] [InlineData("default-missing")]
 [InlineData("source")] [InlineData("package")] [InlineData("channel")] [InlineData("scope")]
 [InlineData("binding")] [InlineData("mapped")] [InlineData("default-source")] [InlineData("default-package")] [InlineData("default-channel")]
 [InlineData("stale")] [InlineData("future")] [InlineData("source-stale")] [InlineData("source-unknown")] [InlineData("comparison")]
 public async Task UnavailableOrUnboundAssessmentNeverOffersUpdateOrInvokesPreparation(string fault)
 {
  var row=BatchElevationTests.Review().Row;var copy=row.Catalog.InstalledCopy!;var a=copy.UpdateAssessment!;
  a=fault switch {
   "false"=>a with{IsUpdateAvailable=false}, "unknown"=>a with{IsUpdateAvailable=null},
   "source"=>a with{SourceId="other"}, "package"=>a with{PackageId="other"}, "channel"=>a with{Channel="beta"}, "scope"=>a with{Scope="machine"},
   "binding"=>a with{InstalledFingerprint=new('A',64)}, "mapped"=>a with{MappedInstalledVersion="0.9"},
   "default-missing"=>a with{DefaultRelease=null}, "default-source"=>a with{DefaultRelease=a.DefaultRelease! with{SourceId="other"}},
   "default-package"=>a with{DefaultRelease=a.DefaultRelease! with{PackageId="other"}}, "default-channel"=>a with{DefaultRelease=a.DefaultRelease! with{Channel="beta"}},
   "stale"=>a with{ObservedAt=DateTimeOffset.UtcNow.AddDays(-2)}, "future"=>a with{ObservedAt=DateTimeOffset.UtcNow.AddMinutes(5)},
   "source-stale"=>a with{SourceUpdatedAt=DateTimeOffset.UtcNow.AddDays(-2)}, "source-unknown"=>a with{SourceUpdatedAt=null},
   "comparison"=>a with{DefaultRelation=VersionRelation.Unknown}, _=>a};
  var page=new Uri("https://example.test/download");
  var binding=new Upracadabra.Core.Providers.ProviderBinding("winget",row.Catalog.Latest!.SourceId,row.Catalog.Latest.PackageId,"",row.Installed.Identity,row.Installed.Scope,row.Installed.Architecture,row.Installed.ProductCode,null){InstalledVersion=row.Installed.InstalledVersion};
  var pageAt=DateTimeOffset.UtcNow;
  row=row with{Catalog=row.Catalog with{InstalledCopy=copy with{UpdateAssessment=fault=="missing"?null:a},NativeBinding=binding,
   Observations=[new(binding,"2.0",VersionRelation.Greater,Upracadabra.Core.Providers.ObservationState.Fresh,pageAt,null,null,page,"Synthetic page observation")],
   OfficialPageActions=[new(binding,page,pageAt,"Verified synthetic official page")],Link=new(DownloadKind.OfficialPage,page,"Synthetic official page")}};
  Assert.False(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow));Assert.Equal("2.0",RowPresentation.AvailableVersion(row));
  Assert.Equal("Newer release",RowPresentation.Status(row,DateTimeOffset.UtcNow));Assert.True(RowPresentation.HasPageAction(row,DateTimeOffset.UtcNow));Assert.False(RowPresentation.CanSayUpToDate(row,DateTimeOffset.UtcNow));
  Assert.Contains("not confirmed",RowPresentation.VersionTip(row));
  var backend=new NoPreparation();await Assert.ThrowsAsync<InvalidOperationException>(()=>new AppUpdateCoordinator(backend).PrepareAsync(row,null,default));Assert.Equal(0,backend.Preparations);
 }
 sealed class NoPreparation:IAppUpdateBackend
 {
  public int Preparations;
  public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct){Preparations++;throw new InvalidOperationException("Must not be reached");}
  public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)=>throw new InvalidOperationException("Never executes");
 }
 [Fact] public void OldSerializedExactCopyWithoutAssessmentFailsActionClosed()
 {
  var row=BatchElevationTests.Review().Row;row=row with{Catalog=row.Catalog with{InstalledCopy=row.Catalog.InstalledCopy! with{UpdateAssessment=null}}};
  var json=JsonSerializer.Serialize(row);Assert.DoesNotContain("UpdateAssessment",json);
  var old=JsonSerializer.Deserialize<AppRow>(json)!;Assert.False(AppUpdateEligibility.CanReview(old,DateTimeOffset.UtcNow));Assert.Equal("2.0",old.Catalog.Latest!.Version);
 }
 [Fact] public void AffirmativeLowerDefaultKeepsGreatestReferenceAndAdvisoryFieldsRemainAdvisory()
 {
  var row=BatchElevationTests.Review().Row;row=row with{Catalog=row.Catalog with{Latest=row.Catalog.Latest! with{Version="3.0",IsApplicable=false,Architecture="unknown",InstallerType="unknown",Scope="unknown"}}};
  row=NativeScanFixture.Available(row,"2.0");Assert.True(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow));
  Assert.Equal("2.0",RowPresentation.AvailableVersion(row));Assert.Equal("Update",RowPresentation.NativeActionLabel(row));Assert.Equal("Catalog latest: 3.0",RowPresentation.SecondaryVersion(row));Assert.Equal("3.0",row.Catalog.Latest!.Version);
 }
 [Theory]
 [InlineData("equal",true)] [InlineData("beyond",true)] [InlineData("unmatched",false)] [InlineData("unknown",false)]
 [InlineData("stale",false)] [InlineData("scope",false)] [InlineData("source",false)] [InlineData("channel",false)] [InlineData("identifier",false)] [InlineData("binding",false)] [InlineData("duplicate-comparison",false)]
 public async Task CompletionRequiresFreshExactNativeComparisonToApprovedTarget(string fault,bool settled)
 {
  var approved=BatchElevationTests.Review().Row;var scan=approved with{Catalog=approved.Catalog with{Latest=approved.Catalog.Latest! with{Version="3.0"}}};
  var current=approved.Installed with{InstalledVersion="2.0.12345"};
  var resolver=new CompletionCatalog(scan.Catalog,fault);var vm=new MainWindowViewModel(new(new FreshInventory(current),resolver),reconciliationDelay:(_,_)=>Task.CompletedTask){UpdatesOnly=false};
  vm.SetSnapshot(new([scan],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
  var result=new BatchUpdateResult([new(scan,BatchItemDisposition.Updated,"Verified approved target",new(true,"Verified approved target","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted}){ConfirmedRow=approved}],1,false);
  await vm.RefreshAfterCompletedUpdatesAsync(result);Assert.Equal(!settled,vm.IsCompletionPending(approved));
  var displayed=Assert.Single(vm.VisibleApps);Assert.Equal("3.0",displayed.Catalog.Latest!.Version);Assert.Equal("2.0.12345",displayed.Installed.InstalledVersion);Assert.False(vm.CanApplyUpdate(displayed));
  if(settled){Assert.False(displayed.IsStale);Assert.Equal("Newer release",RowPresentation.Status(displayed,DateTimeOffset.UtcNow));}else Assert.True(displayed.IsStale);
  vm.StopDependencyChecks();
 }
 [Theory]
 [InlineData("equal",true)] [InlineData("beyond",true)] [InlineData("missing-os",false)]
 [InlineData("wrong-os-family",false)] [InlineData("wrong-os-version",false)] [InlineData("multiple-os",false)]
 [InlineData("native-machine-scope",false)] [InlineData("wrong-binding",false)] [InlineData("missing-assessment",false)] [InlineData("approved-machine-scope",false)]
 public async Task CompletionUsesFreshProvenMsixScopeWithoutRewritingUnknownInventoryScope(string scenario,bool settled)
 {
  var template=BatchElevationTests.Review().Row;
  var original=NativeScanFixture.Available(template with{Installed=InstalledCopyTargetingTests.Msix(null),Catalog=template.Catalog with{Latest=template.Catalog.Latest! with{Version="3.0"}}},"2.0","1.0");
  var approvedApp=original.Installed with{Scope=scenario=="approved-machine-scope"?"machine":"user"};
  var approved=original with{Installed=approvedApp,Catalog=original.Catalog with{Latest=original.Catalog.Latest! with{Version="2.0"},InstalledCopy=original.Catalog.InstalledCopy! with{UpdateAssessment=original.Catalog.InstalledCopy!.UpdateAssessment! with{InstalledFingerprint=UpdatePlanningRequest.Fingerprint(approvedApp),Scope=approvedApp.Scope!}}}};
  var current=original.Installed with{InstalledVersion="2.0.12345"};
  var catalog=new MsixCompletionCatalog(original.Catalog,scenario);
  var vm=new MainWindowViewModel(new(new FreshInventory(current),catalog),reconciliationDelay:(_,_)=>Task.CompletedTask){UpdatesOnly=false};
  try
  {
   vm.SetSnapshot(new([original],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
   var result=new BatchUpdateResult([new(original,BatchItemDisposition.Updated,"Verified approved target",new(true,"Verified approved target","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted}){ConfirmedRow=approved}],1,false);
   await vm.RefreshAfterCompletedUpdatesAsync(result);
   Assert.Equal(!settled,vm.IsCompletionPending(original));
   var displayed=Assert.Single(vm.VisibleApps);
   Assert.Null(original.Installed.Scope);Assert.Null(displayed.Installed.Scope);Assert.Equal(approvedApp.Scope,approved.Installed.Scope);
   Assert.Equal("2.0.12345",displayed.Installed.InstalledVersion);Assert.Equal("3.0",displayed.Catalog.Latest!.Version);Assert.Equal("2.0",approved.Catalog.Latest!.Version);
   Assert.Equal(!settled,displayed.IsStale);Assert.False(vm.CanApplyUpdate(displayed));Assert.True(catalog.OsReads>0);
   if(settled){Assert.Equal(InstalledCopyState.Exact,displayed.Catalog.InstalledCopy!.State);Assert.Equal("user",displayed.Catalog.InstalledCopy.UpdateAssessment!.Scope);Assert.Contains("proven scope: user",displayed.Catalog.InstalledCopy.Reason);}
  }
  finally{vm.StopDependencyChecks();}
 }
 sealed class MsixCompletionCatalog(CatalogResult catalog,string scenario):ICatalogResolver,IInstalledCopyCatalog
 {
  public int OsReads;
  public async Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)
  {
   var copy=await new InstalledCopyTargeting(this).AssessAsync(app,catalog.Latest!.SourceId,catalog.Latest.PackageId,ct);
   return catalog with{CheckedAt=DateTimeOffset.UtcNow,InstalledCopy=copy};
  }
  public Task<InstalledCopySearch> FindLocalAsync(InstalledApp app,CancellationToken ct)=>Task.FromResult(new InstalledCopySearch([InstalledCopyTargetingTests.MsixLocal with{Version=app.InstalledVersion!}]));
  public Task<InstalledCopySearch> FindScopedAsync(InstalledApp app,string source,string id,string scope,CancellationToken ct)
  {
   Assert.Equal("user",scope);
   var mapped=scenario=="beyond"?"2.5":"2.0";
   var assessment=NativeScanFixture.Copy(app,catalog.Latest!,mappedVersion:mapped).UpdateAssessment! with{IsUpdateAvailable=false};
   if(scenario=="wrong-binding")assessment=assessment with{InstalledFingerprint="another-installation"};
   return Task.FromResult(new InstalledCopySearch([InstalledCopyTargetingTests.MsixLocal with{PackageId=id,Version=mapped,Scope=scenario=="native-machine-scope"?"machine":"unknown",UpdateAssessment=scenario=="missing-assessment"?null:assessment}]));
  }
  public Task<IReadOnlyList<CurrentUserMsixRegistration>> FindCurrentUserMsixAsync(string family,CancellationToken ct)
  {
   OsReads++;Assert.Equal(InstalledCopyTargetingTests.OsMsix.PackageFamilyName,family);
   var registration=InstalledCopyTargetingTests.OsMsix with{FullName="Example.App_2.0.12345_x64__family",Version="2.0.12345"};
   return Task.FromResult<IReadOnlyList<CurrentUserMsixRegistration>>(scenario switch{
    "missing-os"=>[],"wrong-os-family"=>[registration with{PackageFamilyName="Another_family"}],"wrong-os-version"=>[registration with{Version="1.2.3.4"}],"multiple-os"=>[registration,registration],_=>[registration]});
  }
 }
 sealed class FreshInventory(InstalledApp app):IInventoryReader
 {public Task<InventorySnapshot> ReadAsync(CancellationToken ct)=>Task.FromResult(new InventorySnapshot([app],[],DateTimeOffset.UtcNow));}
 sealed class CompletionCatalog(CatalogResult catalog,string fault):ICatalogResolver
 {
  public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)
  {
   var copy=NativeScanFixture.Copy(app,catalog.Latest!,mappedVersion:fault=="beyond"?"2.5":"2.0");var a=copy.UpdateAssessment! with{IsUpdateAvailable=false};
   a=fault switch{
    "stale"=>a with{ObservedAt=DateTimeOffset.UtcNow.AddDays(-2)},"scope"=>a with{Scope="machine"},"source"=>a with{SourceId="other"},"channel"=>a with{Channel="beta"},"binding"=>a with{InstalledFingerprint="other"},
    "unknown"=>a with{VersionComparisons=[new("2.0",VersionRelation.Unknown)]},"duplicate-comparison"=>a with{VersionComparisons=[new("2.0",VersionRelation.Equal),new("2.0",VersionRelation.Equal)]},_=>a};
   copy=copy with{UpdateAssessment=a};if(fault=="unmatched")copy=copy with{State=InstalledCopyState.Unknown};if(fault=="identifier")copy=copy with{InstalledIdentity="another"};
   return Task.FromResult(catalog with{Relation=VersionRelation.Greater,CheckedAt=DateTimeOffset.UtcNow,InstalledCopy=copy});
  }
 }
 [Fact] public async Task Exact0313DisclosureAndConsentRemainHistoricalAndCannotExecute()
 {
  var current=await FirefoxVendorExecutionTests.ReviewAsync();var disclosure=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","legacy-firefox-0313-disclosure.txt"));
  var receipt=current.VendorReceipt! with{Disclosure=disclosure};Assert.True(receipt.ValidHistorical(current.Row.Installed,DateTimeOffset.UtcNow));Assert.False(receipt.Valid(current.Row.Installed,DateTimeOffset.UtcNow));
  var historical=current with{VendorReceipt=receipt,InstallerSignature=FirefoxVendorPolicy.Fingerprint(receipt),MaterialConsent=null,
   MaterialEffects=new("mozilla-full-installer-158.0-shipped-build2-v2","This update sets a Firefox data-sharing setting to On and may send installation details to Mozilla, even if browser data sharing is off. It may also reset the time of Firefox's daily default-browser check.",disclosure,current.Row.Installed.FirefoxInstallation!.Root)};
  historical=historical with{MaterialConsent=MaterialEffectsPolicy.Grant(historical,new(historical,MaterialEffectsPolicy.Digest(historical)),Guid.NewGuid(),historical.Fingerprint)};
  var bytes=JsonSerializer.Serialize(historical);var read=JsonSerializer.Deserialize<AppUpdateReview>(bytes)!;Assert.Equal(historical.Fingerprint,read.Fingerprint);Assert.Equal(historical.MaterialConsent,read.MaterialConsent);Assert.Equal(disclosure,read.VendorReceipt!.Disclosure);
  Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([read]));
  Assert.Throws<InvalidOperationException>(()=>MaterialEffectsPolicy.RequireGrant(current with{MaterialConsent=read.MaterialConsent}));
  var directory=Path.Combine(Path.GetTempPath(),"Upracadabra-0313-read-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
  var record=FirefoxVendorBackend.CreateAttemptRecord(current);var attempt=new UpdateJournalAttempt(Guid.NewGuid(),current.Row.Installed,record.Target with{VendorReceipt=receipt},DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,UpdateCompletionEvidence.NativeOperationCompleted);
  var path=Path.Combine(directory,FileUpdateAttemptJournal.FileName);File.WriteAllText(path,JsonSerializer.Serialize(new{Schema=1,Kind="begin",attempt.Id,attempt.Original,attempt.Target,At=DateTimeOffset.UtcNow})+"\n");var before=File.ReadAllBytes(path);
  Assert.Single((await new FileUpdateAttemptJournal(directory).ReadAsync(default)).Attempts);Assert.Equal(before,File.ReadAllBytes(path));
 }

 [Fact] public async Task UnsortedCatalogGreatestAndInstalledAwareDefaultRemainSeparateThroughRealResolver()
 {
  var app=BatchElevationTests.Review().Row.Installed;var catalog=await new CatalogResolver(new UnsortedCatalog()).ResolveAsync(app,default);
  var row=AppStatusEvaluator.Evaluate(app,catalog,DateTimeOffset.UtcNow);Assert.Equal("10.0",catalog.Latest!.Version);
  Assert.Equal("2.0",catalog.InstalledCopy!.UpdateAssessment!.DefaultRelease!.Version);Assert.True(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow));
  Assert.Equal("2.0",RowPresentation.AvailableVersion(row));Assert.Equal("Catalog latest: 10.0",RowPresentation.SecondaryVersion(row));
  Assert.Contains("Native update target: 2.0",RowDetailsFormatter.Format(row));Assert.Contains("Latest in catalog: 10.0",RowDetailsFormatter.Format(row));
 }
 sealed class UnsortedCatalog:IReadOnlyCatalog
 {
  public Task<IReadOnlyList<string>> FindIdentityAsync(string? code,string? family,CancellationToken ct)=>Task.FromResult<IReadOnlyList<string>>(["Fixture.A"]);
  public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source,string id,string architecture,CancellationToken ct)=>Task.FromResult<IReadOnlyList<ReleaseMetadata>>(
   new[]{"2.0","10.0","1.5"}.Select(v=>new ReleaseMetadata(source,id,v,"","unknown","unknown",null){SourceUpdatedAt=DateTimeOffset.UtcNow}).ToArray());
  public VersionRelation CompareVersions(ReleaseMetadata release,string installed)=>Upracadabra.Core.Providers.NumericReleaseVersion.Compare(release.Version,installed);
  public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata release,string scope,string installer,CancellationToken ct)=>Task.FromResult(release with{IsApplicable=false});
  public Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp app,string source,string id,CancellationToken ct)=>Task.FromResult<InstalledCopyAssessment?>(NativeScanFixture.Copy(app,new(source,id,"10.0","","unknown","unknown",null),"2.0"));
 }

 [Fact] public void PreChangeCoreVectorPreservesExactRowReviewAndAttemptHashesWithoutNewScanField()
 {
  using var vector=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"Fixtures","legacy-native-0313-hashes.json")));
  var value=vector.RootElement;Assert.Equal("74e0c7df1d389f2c1430655dba50eb33c47e7e68",value.GetProperty("Baseline").GetString());
  var row=JsonSerializer.Deserialize<AppRow>(value.GetProperty("Row").GetString()!)!;
  Assert.Null(row.Catalog.InstalledCopy!.UpdateAssessment);Assert.False(AppUpdateEligibility.CanReview(row,new(2026,10,17,12,0,0,TimeSpan.Zero)));
  Assert.Equal(value.GetProperty("Row").GetString(),JsonSerializer.Serialize(row));Assert.Equal(value.GetProperty("RowHash").GetString(),FirefoxVendorPolicy.Fingerprint(row));
  var review=JsonSerializer.Deserialize<AppUpdateReview>(value.GetProperty("Review").GetString()!)!;
  Assert.Equal(value.GetProperty("Review").GetString(),JsonSerializer.Serialize(review));Assert.Equal(value.GetProperty("ReviewHash").GetString(),review.Fingerprint);
  var attempt=JsonSerializer.Deserialize<UpdateJournalAttempt>(value.GetProperty("Attempt").GetString()!)!;
  Assert.Equal(value.GetProperty("Attempt").GetString(),JsonSerializer.Serialize(attempt));Assert.Equal(value.GetProperty("AttemptHash").GetString(),FirefoxVendorPolicy.Fingerprint(attempt));
  Assert.Equal(value.GetProperty("SnapshotHash").GetString(),UpdatePlanningRequest.Fingerprint(attempt.Original));
 }

 [Fact] public void VendorTargetIsNotMislabelledAsAnExecutableNativeTarget()
 {
  var row=OwnerOutcomeFixtures.VendorReview().Row;Assert.Contains("Mozilla update target: 158.0",RowPresentation.VersionTip(row));
  Assert.Contains("Native update target: unavailable",RowPresentation.VersionTip(row));Assert.Contains("Latest in catalog: 157.0.1",RowDetailsFormatter.Format(row));
 }
}
