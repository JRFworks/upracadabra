using System.Windows.Controls;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;
namespace Upracadabra.Tests;
[Xunit.Collection("WPF update cards")]
public sealed class SharedReviewCorrectionTests
{
 [Fact] public void DecliningMixedPreparationKeepsFailuresAndOriginalRows()
 {
  var review=BatchElevationTests.Review();var other=review.Row with{Installed=review.Row.Installed with{Identity="blocked-copy",Name="Blocked app"}};
  var failure=AppUpdatePreparationFailure.FromException(new InvalidOperationException("Synthetic detail"),AppUpdatePreparationStage.SourceConnection);
  var preparation=new BatchUpdatePreparation([new(review.Row,review,null),new(other,null,failure.Message){PreparationFailure=failure}],DateTimeOffset.UtcNow);
  var result=preparation.Decline();Assert.Equal(2,result.Items.Count);Assert.Equal(0,result.AttemptedCount);
  Assert.Same(review.Row,result.Items[0].Row);Assert.Equal(BatchItemDisposition.Cancelled,result.Items[0].Disposition);Assert.Equal(UpdateCompletionEvidence.NoMutation,result.Items[0].NativeResult?.CompletionEvidence);
  Assert.Same(other,result.Items[1].Row);Assert.Equal(BatchItemDisposition.Blocked,result.Items[1].Disposition);Assert.Same(failure,result.Items[1].PreparationFailure);Assert.Equal(failure.Message,result.Items[1].Message);Assert.Null(result.Items[1].NativeResult);
 }
 [Fact] public void BlockedReasonWithoutExceptionSurvivesSourceReviewAndDismissal()=>Sta(()=>
 {
  var review=BatchElevationTests.Review() with{SourceConsentRequired=true,SourceAgreements=[new("Source","Source terms","")]};
  var blocked=review.Row with{Installed=review.Row.Installed with{Identity="blocked-copy",Name="Blocked app"}};
  var preparation=new BatchUpdatePreparation([new(review.Row,review,null),new(blocked,null,"This installation must be checked again before updating.")],DateTimeOffset.UtcNow);
  var modal=ModalContent.Batch(preparation);Assert.False(modal.ConfirmButton.IsEnabled);Assert.NotNull(modal.SourceButton);
  Assert.Contains(modal.Body.Children.OfType<TextBlock>(),x=>x.Text.Contains(preparation.Items[1].BlockedReason!));
  var result=preparation.Decline();Assert.Equal(BatchItemDisposition.Cancelled,result.Items[0].Disposition);Assert.Equal(BatchItemDisposition.Blocked,result.Items[1].Disposition);Assert.Equal(preparation.Items[1].BlockedReason,result.Items[1].Message);
 });
 [Fact] public void LongPreparationDiagnosticsStayOptionalAndBounded()=>Sta(()=>
 {
  var review=BatchElevationTests.Review();var failure=new AppUpdatePreparationFailure(AppUpdatePreparationStage.NativeApplicability,new string('s',2048),new string('d',32768),UpdateErrorOrigin.ManagedPolicy,null,null,[]);
  var modal=ModalContent.Batch(new([new(review.Row,null,failure.Message){PreparationFailure=failure}],DateTimeOffset.UtcNow));
  var summary=Assert.Single(modal.Body.Children.OfType<TextBlock>());Assert.True(summary.Text.Length<1200);Assert.DoesNotContain("dddd",summary.Text);
  var details=Assert.Single(modal.Body.Children.OfType<Expander>());Assert.False(details.IsExpanded);Assert.True(Assert.IsType<TextBlock>(details.Content).Text.Length<=16387);
  Assert.Contains(review.Row.Installed.Name,System.Windows.Automation.AutomationProperties.GetName(details));
 });
 [Theory][InlineData(false)][InlineData(true)]
 public void BlockedReviewKeepsReasonAndOptionalDiagnostics(bool sourceContinued)=>Sta(()=>
 {
  var review=BatchElevationTests.Review();var failure=AppUpdatePreparationFailure.FromException(new InvalidOperationException("Synthetic native applicability detail"),AppUpdatePreparationStage.NativeApplicability);
  var modal=ModalContent.Batch(new([new(review.Row,review with{SourceConsentRequired=true},null)],DateTimeOffset.UtcNow));
  var blocked=new BatchUpdatePreparation([new(review.Row,null,failure.Message){PreparationFailure=failure}],DateTimeOffset.UtcNow);
  if(sourceContinued)modal.SetReviews(blocked.Items,blocked.Fingerprint);else modal=ModalContent.Batch(blocked);
  Assert.False(modal.ConfirmButton.IsEnabled);Assert.Null(modal.SourceButton);
  Assert.Contains(modal.Body.Children.OfType<TextBlock>(),x=>x.Text.Contains(failure.Message));
  var details=Assert.Single(modal.Body.Children.OfType<Expander>());
  var diagnosis=Assert.IsType<TextBlock>(details.Content).Text;
  Assert.Contains("Stage: NativeApplicability",diagnosis);
  Assert.Contains("Origin: ManagedPolicy",diagnosis);
  Assert.Contains("Managed code: 0x80131509",diagnosis);
  Assert.DoesNotContain("Synthetic native applicability detail",diagnosis);
  Assert.Contains("Synthetic native applicability detail",failure.Detail);
 });
 [Theory][InlineData(false)][InlineData(true)]
 public async Task CancellationDuringPrecedingAwaitDoesNotAdmitInventory(bool dependencyHeld)
 {
  var row=BatchElevationTests.Review().Row;var clock=new AwaitClock();var recovery=new Recovery();var held=new ReleasedInventory(row.Installed);
  var vm=new MainWindowViewModel(new(held,new CompletionResolver(row.Catalog)),timeProvider:clock,dependency:dependencyHeld?recovery:null,reconciliationDelay:(_,_)=>Task.CompletedTask);
  vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
  Task? preceding=null;if(!dependencyHeld){preceding=vm.RefreshAsync();await held.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));}
  var operation=vm.RefreshAfterCompletedUpdatesAsync(Completed(row));await clock.WaitStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
  vm.CancelRefresh();
  held.Release.SetResult();if(dependencyHeld)recovery.Result.SetResult(new(false,"Available",[]));
  await operation.WaitAsync(TimeSpan.FromSeconds(3));if(preceding is not null)await preceding;
  Assert.Equal(dependencyHeld?0:1,held.Calls);Assert.True(vm.IsCompletionPending(row));Assert.False(vm.CanApplyUpdate(row));Assert.Equal(0,vm.UpdateCount);
  if(dependencyHeld){Assert.False(recovery.Cancelled);Assert.False((await vm.CheckDependencyAsync()).NativeReadsPaused);}
  vm.StopDependencyChecks();
 }
 sealed class AwaitClock:TimeProvider
 {
  public TaskCompletionSource WaitStarted=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public override ITimer CreateTimer(TimerCallback callback,object? state,TimeSpan dueTime,TimeSpan period){var timer=TimeProvider.System.CreateTimer(callback,state,dueTime,period);WaitStarted.TrySetResult();return timer;}
 }
 sealed class ReleasedInventory(InstalledApp row):IInventoryReader
 {
  public int Calls;public TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);public TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
  public async Task<InventorySnapshot> ReadAsync(CancellationToken ct){Calls++;Started.TrySetResult();await Release.Task;ct.ThrowIfCancellationRequested();return new([row],[],DateTimeOffset.UtcNow);}
 }
 [Fact] public void VendorReviewUsesCommonUpdateActionAndNoUnobservedClosureAdvice()=>Sta(()=>
 {
  var review=OwnerOutcomeFixtures.VendorReview();var modal=ModalContent.Update(review);
  Assert.Equal("Update",RowPresentation.NativeActionLabel(review.Row));
  Assert.DoesNotContain("Close Firefox first",review.VendorReceipt!.Disclosure);
  Assert.Equal("Update",modal.ConfirmButton.Content);Assert.Equal("Cancel",modal.CancelButton.Content);
  Assert.True(modal.ConfirmButton.IsEnabled);
 });
 [Fact] public void PackageTermsAreInInitialReviewAndRequireExplicitAcceptance()=>Sta(()=>
 {
  var review=BatchElevationTests.Review() with {PackageAgreements=[new("License","Exact package terms","https://example.test/terms")]};
  var modal=ModalContent.Update(review);Assert.False(modal.ConfirmButton.IsEnabled);
  Assert.Contains(modal.Body.Children.OfType<TextBlock>(),x=>x.Text=="Exact package terms");
  var consent=Assert.Single(modal.Acceptances).Value;Assert.False(consent.IsChecked==true);consent.IsChecked=true;Assert.True(modal.ConfirmButton.IsEnabled);
 });
 [Fact] public void SourceOnlyReviewCannotAuthorizeInstallation()=>Sta(()=>
 {
  var review=BatchElevationTests.Review() with {SourceConsentRequired=true,SourceAgreements=[new("Source","Exact source terms","https://example.test/source")]};
  var modal=ModalContent.Update(review);Assert.False(modal.ConfirmButton.IsEnabled);
  Assert.Contains(modal.Body.Children.OfType<TextBlock>(),x=>x.Text=="Exact source terms");
 });
 [Fact] public async Task ConcurrentDependencyCheckSharesRealUnpausedResultBeforeCoalescedInventory()
 {
  var row=BatchElevationTests.Review().Row;var recovery=new Recovery();var inventory=new Inventory(row.Installed);
  var vm=new MainWindowViewModel(new(inventory,new Resolver(row.Catalog)),dependency:recovery);
  var checking=vm.CheckDependencyAsync();var refreshing=vm.RefreshAsync();var duplicate=vm.RefreshAsync();
  Assert.False(refreshing.IsCompleted);Assert.Equal(0,inventory.Calls);
  recovery.Result.SetResult(new(false,"Available",[]));await Task.WhenAll(checking,refreshing,duplicate);
  Assert.Equal(1,recovery.Calls);Assert.Equal(1,inventory.Calls);Assert.False(vm.NativeReadsPaused);vm.StopDependencyChecks();
 }
 [Fact] public async Task PendingDependencyMessageNamesAppInstallerRegistration()
 {
  var fixture=await OwnerOutcomeFixtures.PendingAsync(Path.Combine(Path.GetTempPath(),"upracadabra-task3-"+Guid.NewGuid()));
  var state=await fixture.Recovery.CheckAsync(default);Assert.True(state.NativeReadsPaused);
  Assert.Contains("App Installer",state.Message);Assert.Contains("registration",state.Message);Assert.DoesNotContain("Windows activation",state.Message);
 }
 [Fact] public async Task CompletedUpdateRetriesOldInventoryAndPublishesFreshProjection()
 {
  var row=BatchElevationTests.Review().Row;var next=row.Installed with{InstalledVersion="2.0"};var inventory=new SequenceInventory(row.Installed,next);var resolver=new CompletionResolver(row.Catalog);
  var vm=new MainWindowViewModel(new(inventory,resolver)){UpdatesOnly=false};vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));vm.SearchText=row.Installed.Name;vm.SelectedKey=MainWindowViewModel.RowKey(row);
  await vm.RefreshAfterCompletedUpdatesAsync(Completed(row));
  Assert.Equal(2,inventory.Calls);Assert.Equal("2.0",Assert.Single(vm.VisibleApps).Installed.InstalledVersion);Assert.Equal(0,vm.UpdateCount);Assert.Equal("No update available",RowPresentation.Status(vm.VisibleApps.Single(),DateTimeOffset.UtcNow));
  vm.UpdatesOnly=true;Assert.Empty(vm.VisibleApps);vm.StopDependencyChecks();
 }
 [Fact] public async Task CancellingCompletionInventoryDoesNotStartAnotherScan()
 {
  var row=BatchElevationTests.Review().Row;var inventory=new HeldInventory();
  var vm=new MainWindowViewModel(new(inventory,new CompletionResolver(row.Catalog)),reconciliationDelay:(_,_)=>Task.CompletedTask);
  vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));var operation=vm.RefreshAfterCompletedUpdatesAsync(Completed(row));
  await inventory.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));vm.CancelRefresh();await operation.WaitAsync(TimeSpan.FromSeconds(3));
  Assert.Equal(1,inventory.Calls);Assert.True(vm.IsCompletionPending(row));Assert.Equal(0,vm.UpdateCount);vm.StopDependencyChecks();inventory.Result.TrySetResult(new([row.Installed],[],DateTimeOffset.UtcNow));
 }
 sealed class HeldInventory:IInventoryReader {public int Calls;public TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);public TaskCompletionSource<InventorySnapshot> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);public Task<InventorySnapshot> ReadAsync(CancellationToken ct){Calls++;Started.TrySetResult();return Result.Task.WaitAsync(ct);}}
 [Theory][InlineData("old")][InlineData("incomplete")][InlineData("failed")][InlineData("removed")][InlineData("different-instance")]
 public async Task CompletionEvidenceStaysBoundedAndHonest(string kind)
 {
  var row=BatchElevationTests.Review().Row;var inventory=new EdgeInventory(row.Installed,kind);
  var vm=new MainWindowViewModel(new(inventory,new CompletionResolver(row.Catalog)),reconciliationDelay:(_,_)=>Task.CompletedTask){UpdatesOnly=false};
  vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));await vm.RefreshAfterCompletedUpdatesAsync(Completed(row));
  var removed=kind is "removed" or "different-instance";
  Assert.Equal(3,inventory.Calls);Assert.True(vm.IsCompletionPending(row));
  if(!removed){Assert.True(Assert.Single(vm.VisibleApps).IsStale);Assert.False(vm.CanApplyUpdate(row));Assert.Equal(0,vm.UpdateCount);Assert.Contains(vm.CoverageWarnings,x=>x.Contains("could not confirm"));}
  if(kind=="different-instance")Assert.Equal("independent-copy",Assert.Single(vm.VisibleApps).Installed.Identity);
  vm.StopDependencyChecks();
 }
 [Fact] public async Task CompletionWaitsForOwnershipAndCoalescesConcurrentRequests()
 {
  var row=BatchElevationTests.Review().Row;var inventory=new SequenceInventory(row.Installed with{InstalledVersion="2.0"});
  var waiting=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
  var vm=new MainWindowViewModel(new(inventory,new CompletionResolver(row.Catalog)),reconciliationDelay:(_,_)=>{waiting.TrySetResult();return release.Task;});
  vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));using var lease=vm.TryBeginUpdateCommand();
  var first=vm.RefreshAfterCompletedUpdatesAsync(Completed(row));var second=vm.RefreshAfterCompletedUpdatesAsync(Completed(row));Assert.Same(first,second);
  await waiting.Task.WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(0,inventory.Calls);lease!.Dispose();release.SetResult();await first;Assert.Equal(1,inventory.Calls);vm.StopDependencyChecks();
 }
 [Fact] public async Task ClosingDuringCompletionRejectsLateInventoryAndFurtherWork()
 {
  var row=BatchElevationTests.Review().Row;var inventory=new HeldInventory();var vm=new MainWindowViewModel(new(inventory,new CompletionResolver(row.Catalog)),reconciliationDelay:(_,_)=>Task.CompletedTask){UpdatesOnly=false};
  vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));var running=vm.RefreshAfterCompletedUpdatesAsync(Completed(row));await inventory.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));vm.StopDependencyChecks();
  var notifications=0;vm.PropertyChanged+=(_,_)=>notifications++;inventory.Result.TrySetResult(new([row.Installed with{InstalledVersion="2.0"}],[],DateTimeOffset.UtcNow));await running;
  Assert.Equal(1,inventory.Calls);Assert.Equal(0,notifications);Assert.Equal("1.0",vm.VisibleApps.Single().Installed.InstalledVersion);await vm.RefreshAfterCompletedUpdatesAsync(Completed(row));Assert.Equal(1,inventory.Calls);
 }
 [Theory][InlineData(UpdateCompletionEvidence.Unknown)][InlineData(UpdateCompletionEvidence.NoMutation)]
 public async Task UnverifiedOrCancelledOutcomeDoesNotClaimCompletion(UpdateCompletionEvidence evidence)
 {
  var row=BatchElevationTests.Review().Row;var inventory=new SequenceInventory(row.Installed);var vm=new MainWindowViewModel(new(inventory,new CompletionResolver(row.Catalog)));
  await vm.RefreshAfterCompletedUpdatesAsync(new([new(row,BatchItemDisposition.Uncertain,"Unknown",new(false,"Unknown","Cancelled"){CompletionEvidence=evidence})],1,true));Assert.Equal(0,inventory.Calls);Assert.False(vm.IsCompletionPending(row));vm.StopDependencyChecks();
 }
 [Fact] public void ReplacingFactsInSameModalCapturesOnlyNewDisplayedEffects()=>Sta(()=>
 {
  var review=OwnerOutcomeFixtures.VendorReview();var modal=ModalContent.Update(review);var old=Assert.Single(modal.EffectsConsents).Value;Assert.True(modal.ConfirmButton.IsEnabled);
  var changed=review with{MaterialEffects=review.MaterialEffects! with{Summary="Changed visible consequence"}};
  modal.SetReviews([new(changed.Row,changed,null)],changed.Fingerprint);var receipt=Assert.Single(modal.EffectsConsents).Value;Assert.Same(changed,receipt.DisplayedReview);Assert.NotEqual(old.EffectsDigest,receipt.EffectsDigest);Assert.True(modal.ConfirmButton.IsEnabled);Assert.Empty(modal.Body.Children.OfType<CheckBox>());
 });
 [Fact] public void NativeAccessibleActionDescribesSelectedVendorTarget()=>Sta(()=>
 {
  var row=OwnerOutcomeFixtures.VendorReview().Row;var name=new RowConverter().Convert(row,typeof(string),"ApplyName",System.Globalization.CultureInfo.InvariantCulture).ToString()!;
  Assert.Contains("Mozilla",name);Assert.Contains("158.0",name);Assert.DoesNotContain("157.0.1",name);
 });
 sealed class EdgeInventory(InstalledApp app,string kind):IInventoryReader
 {
  public int Calls;
  public Task<InventorySnapshot> ReadAsync(CancellationToken ct)
  {Calls++;if(kind=="failed")throw new IOException("Synthetic failure");return Task.FromResult(new InventorySnapshot(kind is "incomplete" or "removed"?[]:[kind=="different-instance"?app with{Identity="independent-copy",ProductCode="other",InstalledVersion="2.0"}:app],kind=="incomplete"?["Synthetic incomplete inventory"]:[],DateTimeOffset.UtcNow));}
 }
 [Fact] public async Task SelectedReviewTargetDrivesReconciliationInsteadOfOriginalScanTarget()
 {
  var review=BatchElevationTests.Review().Row;var scanned=review with{Catalog=review.Catalog with{Latest=review.Catalog.Latest! with{Version="3.0"}}};
  var inventory=new SequenceInventory(review.Installed with{InstalledVersion="2.0"});var vm=new MainWindowViewModel(new(inventory,new CompletionResolver(scanned.Catalog)),reconciliationDelay:(_,_)=>Task.CompletedTask){UpdatesOnly=false};
  vm.SetSnapshot(new([scanned],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));var result=Completed(scanned);result=result with{Items=[result.Items[0] with{ConfirmedRow=review}]};await vm.RefreshAfterCompletedUpdatesAsync(result);Assert.Equal(1,inventory.Calls);Assert.False(vm.IsCompletionPending(review));Assert.Equal("2.0",vm.VisibleApps.Single().Installed.InstalledVersion);vm.StopDependencyChecks();
 }
 [Fact] public async Task RealDependencyPauseKeepsCompletionPendingUntilActualUnpausedCheck()
 {
  var row=BatchElevationTests.Review().Row;var recovery=new SwitchRecovery();var inventory=new SequenceInventory(row.Installed with{InstalledVersion="2.0"});var delayCount=0;
  var vm=new MainWindowViewModel(new(inventory,new CompletionResolver(row.Catalog)),dependency:recovery,reconciliationDelay:(_,_)=>{Assert.Equal(0,inventory.Calls);delayCount++;recovery.Paused=false;return Task.CompletedTask;});
  vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));await vm.RefreshAfterCompletedUpdatesAsync(Completed(row));Assert.Equal(1,delayCount);Assert.Equal(1,inventory.Calls);Assert.False(vm.IsCompletionPending(row));vm.StopDependencyChecks();
 }
 sealed class SwitchRecovery:IDependencyReconciliation {public bool Paused=true;public Task<DependencyReconciliationState> CheckAsync(CancellationToken ct)=>Task.FromResult(new DependencyReconciliationState(Paused,"Fixture registration check",[]));}
 static BatchUpdateResult Completed(AppRow row)=>new([new(row,BatchItemDisposition.Updated,"Verified",new(true,"Verified","Ok"){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted})],1,false);
 sealed class SequenceInventory(params InstalledApp[] apps):IInventoryReader {public int Calls;public Task<InventorySnapshot> ReadAsync(CancellationToken ct)=>Task.FromResult(new InventorySnapshot([apps[Math.Min(Calls++,apps.Length-1)]],[],DateTimeOffset.UtcNow));}
 sealed class CompletionResolver(CatalogResult catalog):ICatalogResolver {public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>Task.FromResult(catalog with{Latest=catalog.Latest,Relation=Upracadabra.Core.Providers.NumericReleaseVersion.Compare(catalog.Latest!.Version,app.InstalledVersion),CheckedAt=DateTimeOffset.UtcNow,InstalledCopy=NativeScanFixture.Copy(app,catalog.Latest!)});}
 sealed class Recovery:IDependencyReconciliation {public bool Cancelled;public int Calls;public TaskCompletionSource<DependencyReconciliationState> Result=new(TaskCreationOptions.RunContinuationsAsynchronously);public Task<DependencyReconciliationState> CheckAsync(CancellationToken ct){Calls++;ct.Register(()=>Cancelled=true);return Result.Task;}}
 sealed class Inventory(InstalledApp app):IInventoryReader {public int Calls;public Task<InventorySnapshot> ReadAsync(CancellationToken ct){Calls++;return Task.FromResult(new InventorySnapshot([app],[],DateTimeOffset.UtcNow));}}
 sealed class Resolver(CatalogResult catalog):ICatalogResolver {public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>Task.FromResult(catalog);}
 static void Sta(Action action){Exception? error=null;var thread=new Thread(()=>{try{action();}catch(Exception e){error=e;}});thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();if(error is not null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();}
}
