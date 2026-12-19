using System.Windows.Automation;
using System.Windows.Controls;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
[Xunit.Collection("WPF update cards")]
public class FirefoxPrivacyModalTests
{
 [Fact] public async Task ActualSingleUpdateIncludesVisibleMaterialEffectsWithoutExtraCheckbox()
 {
  var review=await new FirefoxVendorBackend(new FirefoxVendorExecutionTests.Environment(),FirefoxVendorExecutionTests.Metadata(new())).PrepareAsync(FirefoxVendorExecutionTests.Row(),null,default);
  Sta(()=>{var modal=ModalContent.Update(review);Assert.Empty(modal.Body.Children.OfType<CheckBox>());Assert.True(modal.ConfirmButton.IsEnabled);Assert.Equal("Update",modal.ConfirmButton.Content);Assert.Equal("Cancel",modal.CancelButton.Content);Assert.True(modal.CancelButton.IsDefault);Assert.Contains(modal.Body.Children.OfType<TextBlock>(),x=>x.Text.Contains("Firefox's installer may send update and computer details to Mozilla"));});
 }
 [Fact] public async Task ActualMixedYesIncludesEveryReadyMembersVisibleEffects()
 {
  var review=await new FirefoxVendorBackend(new FirefoxVendorExecutionTests.Environment(),FirefoxVendorExecutionTests.Metadata(new())).PrepareAsync(FirefoxVendorExecutionTests.Row(),null,default);
  var native=BatchElevationTests.Review();Sta(()=>{var modal=ModalContent.Batch(new([new(review.Row,review,null),new(native.Row,native,null)],DateTimeOffset.UtcNow));Assert.Empty(modal.Body.Children.OfType<CheckBox>());Assert.True(modal.ConfirmButton.IsEnabled);Assert.DoesNotContain(modal.Body.Children.OfType<TextBlock>(),x=>x.Text.Contains("skipped"));});
 }
 [Fact] public async Task NonFirefoxEffectsAndLegalTermsUseOneDisplayedAuthority()
 {
  var backend=new MaterialEffectsConsentTests.Adapter();backend.Change=r=>r with{PackageAgreements=[new("Terms","Exact legal terms","")]};
  var coordinator=new BatchUpdateCoordinator(backend);var p=await coordinator.PrepareAsync([BatchElevationTests.Review().Row],default);
  IReadOnlyDictionary<string,DisplayedEffectsConsent>? effects=null;IReadOnlyList<BatchLegalAcceptance>? legal=null;
  Sta(()=>{var modal=ModalContent.Batch(p);Assert.False(modal.ConfirmButton.IsEnabled);Assert.Equal(p.Items[0].Review!.MaterialEffects!.Summary,Assert.Single(modal.Body.Children.OfType<TextBlock>(),x=>x.Text==backend.Effects!.Summary).Text);Assert.Single(modal.Body.Children.OfType<CheckBox>()).IsChecked=true;Assert.True(modal.ConfirmButton.IsEnabled);effects=modal.EffectsConsents;legal=modal.CaptureLegalAcceptances();});
  var result=await coordinator.ConfirmAsync(p,p.CreateConfirmation(),new Progress<BatchUpdateProgress>(),default,(review,ct)=>Task.FromResult<BatchLegalAcceptance?>(legal!.Single()),effects);
  Assert.Equal(1,result.AttemptedCount);Assert.Equal(1,backend.Applies);
 }
 [Fact] public void ReplacingDisplayedEffectsDoesNotMutatePreviouslyCapturedReceipt()=>Sta(()=>
 {
  var review=BatchElevationTests.Review() with{MaterialEffects=new("generic-v1","Visible first consequence","Details","Installation")};var modal=ModalContent.Update(review);var old=modal.EffectsConsents;
  var changed=review with{MaterialEffects=review.MaterialEffects with{Summary="Visible new consequence"}};modal.SetReviews([new(changed.Row,changed,null)],changed.Fingerprint);
  Assert.Same(review,Assert.Single(old).Value.DisplayedReview);Assert.Same(changed,Assert.Single(modal.EffectsConsents).Value.DisplayedReview);
 });
 [Fact] public void LongQueueShowsMaterialEffectsBeforeScrollingAndListsEveryTarget()=>Sta(()=>
 {
  var vendor=OwnerOutcomeFixtures.VendorReview();var reviews=Enumerable.Range(0,20).Select(i=>BatchElevationTests.Review("Fixture."+i)).Append(vendor).ToArray();
  var modal=ModalContent.Batch(new(reviews.Select(r=>new BatchReviewItem(r.Row,r,null)).ToArray(),DateTimeOffset.UtcNow));
  modal.Measure(new System.Windows.Size(470,380));modal.Arrange(new System.Windows.Rect(0,0,470,380));modal.UpdateLayout();
  var scroll=((Grid)modal.Content).Children.OfType<ScrollViewer>().Single();
  Assert.True(scroll.ScrollableHeight>0);
  Assert.Same(vendor,Assert.Single(modal.EffectsConsents).Value.DisplayedReview);
  var effect=Assert.Single(modal.Body.Children.OfType<TextBlock>(),x=>x.Text==vendor.MaterialEffects!.Summary);
  var bounds=effect.TransformToAncestor(scroll).TransformBounds(new System.Windows.Rect(effect.RenderSize));
  Assert.True(bounds.Top>=0 && bounds.Bottom<=scroll.ActualHeight);
  var rows=modal.Body.Children.OfType<UpdateAppCard>().ToArray();
  Assert.Equal(reviews.Length,rows.Length);
  foreach(var r in reviews)
  {
   var row=Assert.Single(rows,x=>ReferenceEquals(x.Review,r));
   Assert.Equal(SelectedExecutionTarget.For(r.Row)!.Version,row.Target.Text);
   Assert.Equal(RowPresentation.Title(r.Row,DateTimeOffset.UtcNow),row.AppTitle.Text);
  }
  Assert.Equal("Update 21 apps",modal.ConfirmButton.Content);
  Assert.True(modal.CancelButton.IsDefault);
  Assert.True(modal.ConfirmButton.TransformToAncestor(modal).TransformBounds(new System.Windows.Rect(modal.ConfirmButton.RenderSize)).Bottom<=modal.ActualHeight);
 });
 [Theory] [InlineData(1)] [InlineData(20)]
 public void BlockedNativeReasonsCannotHideReadyMaterialDecision(int count)=>Sta(()=>
 {
  var vendor=OwnerOutcomeFixtures.VendorReview();
  var blocked=Enumerable.Range(0,count).Select(i=>new BatchReviewItem(BatchElevationTests.Review("Blocked."+i).Row,null,
   $"Blocked member {i}: "+string.Concat(Enumerable.Repeat("Update information is unavailable. ",40))+$"Close app {i} and check again.")).ToArray();
  var preparation=new BatchUpdatePreparation(blocked.Append(new(vendor.Row,vendor,null)).ToArray(),DateTimeOffset.UtcNow);
  var modal=ModalContent.Batch(preparation);
  modal.Measure(new System.Windows.Size(470,380));modal.Arrange(new System.Windows.Rect(0,0,470,380));modal.UpdateLayout();
  var scroll=((Grid)modal.Content).Children.OfType<ScrollViewer>().Single();
  Assert.True(scroll.ScrollableHeight<1,$"Decision needs {scroll.ScrollableHeight} DIPs scrolling");
  var effect=Assert.Single(modal.Body.Children.OfType<TextBlock>(),x=>x.Text==vendor.MaterialEffects!.Summary);
  var effectBounds=effect.TransformToAncestor(scroll).TransformBounds(new System.Windows.Rect(effect.RenderSize));
  Assert.True(effectBounds.Top>=0&&effectBounds.Bottom<=scroll.ActualHeight);
  foreach(var button in new[]{modal.CancelButton,modal.ConfirmButton})
  {var bounds=button.TransformToAncestor(modal).TransformBounds(new System.Windows.Rect(button.RenderSize));Assert.True(bounds.Top>=0&&bounds.Bottom<=modal.ActualHeight);}
  Assert.True(modal.ConfirmButton.IsEnabled);Assert.True(modal.CancelButton.IsDefault);Assert.Empty(modal.Body.Children.OfType<CheckBox>());
  Assert.Same(vendor,Assert.Single(modal.EffectsConsents).Value.DisplayedReview);
  var details=Assert.Single(modal.Body.Children.OfType<Expander>());Assert.Contains("Blocked",AutomationProperties.GetName(details));
  details.IsExpanded=true;modal.UpdateLayout();var text=Assert.IsType<TextBlock>(details.Content);Assert.True(details.IsExpanded);
  foreach(var item in blocked){Assert.Contains(item.Row.Installed.Name,text.Text);Assert.Contains(item.BlockedReason!,text.Text);}
  var result=preparation.Decline();Assert.Equal(0,result.AttemptedCount);
  foreach(var item in blocked){var outcome=Assert.Single(result.Items,x=>x.Row==item.Row);Assert.Equal(BatchItemDisposition.Blocked,outcome.Disposition);Assert.Equal(item.BlockedReason,outcome.Message);}
  var cancelled=Assert.Single(result.Items,x=>x.Disposition==BatchItemDisposition.Cancelled);Assert.Same(vendor.Row,cancelled.Row);Assert.Equal(UpdateCompletionEvidence.NoMutation,cancelled.NativeResult!.CompletionEvidence);
 });
 static void Sta(Action action){Exception? error=null;var thread=new Thread(()=>{try{action();}catch(Exception e){error=e;}});thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();if(error is not null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();}
}
