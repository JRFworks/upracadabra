using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.App;
public partial class MainWindow
{
    // Inert, explicitly invoked native WPF regression profile; never production composition.
    private async Task RunOwnerCorrectionDiagnosticAsync()
    {
        var directory=smokeDirectory!;Directory.CreateDirectory(directory);var app=(App)Application.Current;
        var checks=new List<string>();var frames=new List<object>();var geometry=new List<object>();
        void Require(bool value,string text){checks.Add((value?"PASS: ":"FAIL: ")+text);if(!value)throw new InvalidOperationException(text);}
        async Task Idle()=>await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        async Task Capture(string name){await Idle();SaveWindowScreenshot(this,Path.Combine(directory,name+".png"));}
        IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {yield return root;for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var child in Descendants(VisualTreeHelper.GetChild(root,i)))yield return child;}
        string Text(ModalContent content)=>string.Join("\n",Descendants(content).OfType<TextBlock>().Select(x=>x.Text));
        async Task WaitFor(string heading)
        {for(var i=0;i<100;i++){await Idle();if(currentModal?.Heading==heading)return;await Task.Delay(50);}throw new InvalidOperationException("Expected modal: "+heading);}
        static UpdateAppCard Card(ModalContent content) => content.Body.Children.OfType<UpdateAppCard>().Single();
        async Task FinishResults(string heading, string? screenshot=null)
        {
            await WaitFor(heading);
            Require(currentModal!.CancelButton.Content.ToString()=="Done","Results have a single Done action");
            if(screenshot is not null)await Capture(screenshot);
            CompleteModal(false);
        }
        void Snapshot(IReadOnlyList<AppRow> rows)=>viewModel.SetSnapshot(new(rows,["Illustrative owner UI regression fixture; not this PC’s inventory."],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
        try
        {
            Snapshot(MockupRows());viewModel.AllApps=true;
            // Do not repair layout, reset magicPlayed or force OS animation settings before these samples.
            var watch=Stopwatch.StartNew();
            foreach(var at in new[]{0,130,260,420,900,1200})
            {var delay=at-(int)watch.ElapsedMilliseconds;if(delay>0)await Task.Delay(delay);await Capture($"natural-{at:0000}");frames.Add(new{TargetMilliseconds=at,ActualMilliseconds=naturalWatch.ElapsedMilliseconds,WordmarkOpacity=ApprovedHeaderArtwork.Opacity,StaticArtworkVisible=ApprovedHeaderArtwork.IsVisible,SurfaceRebuilds=headerSurfaceRebuilds,ActualWidth,ActualHeight,DpiScale=VisualTreeHelper.GetDpi(this).DpiScaleX});}
            Require(app.OwnerUiProfile!="minimum"||(Math.Abs(ActualWidth-MinWidth)<1&&Math.Abs(ActualHeight-MinHeight)<1),$"Minimum profile records actual fitted minimum dimensions ({ActualWidth}×{ActualHeight} DIP; minimum {MinWidth}×{MinHeight})");
            Require(app.IsHighContrast?!ApprovedHeaderArtwork.IsVisible&&NativeWordmark.IsVisible:ApprovedHeaderArtwork.IsVisible&&ApprovedHeaderArtwork.OpacityMask is ImageBrush&&!NativeWordmark.IsVisible,"Original wordmark is readable and honors high contrast");
            if(AllowsMotion){Require(naturalBegins==1&&naturalCompletions==1,"One natural flourish starts and completes without a reset");Require(frames.Any(x=>(double)x.GetType().GetProperty("WordmarkOpacity")!.GetValue(x)!<1),"Natural timed frame has visible wordmark transition");}
            else Require(naturalBegins==0&&headerFlourish is null&&!AmbientMotionRunning,"Initially reduced motion/high contrast has no clocks");
            Require(ApprovedHeaderArtwork.Opacity==1,"Wordmark is fully visible");
            File.WriteAllText(Path.Combine(directory,"natural-magic-trace.json"),JsonSerializer.Serialize(new{Profile=app.OwnerUiProfile,MotionAllowed=AllowsMotion,Begins=naturalBegins,Completions=naturalCompletions,Trace=naturalMagicTrace,Frames=frames},new JsonSerializerOptions{WriteIndented=true}));
            // Measure the actual glyph/content slot before and after keyboard focus.
            SearchBox.Focus();await Idle();var idleSize=RefreshGlyph.RenderSize;geometry.Add(new{State="unfocused",Width=idleSize.Width,Height=idleSize.Height,ButtonWidth=RefreshButton.ActualWidth,ButtonHeight=RefreshButton.ActualHeight});await Capture("refresh-unfocused");
            OnKeyDown(this,new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(this)!,0,Key.Tab){RoutedEvent=Keyboard.PreviewKeyDownEvent});SearchBox.MoveFocus(new(FocusNavigationDirection.Next));await Idle();Require(RefreshButton.IsKeyboardFocusWithin,"Keyboard traversal reaches Refresh");var focusedSize=RefreshGlyph.RenderSize;geometry.Add(new{State="keyboard-focused",Width=focusedSize.Width,Height=focusedSize.Height,ButtonWidth=RefreshButton.ActualWidth,ButtonHeight=RefreshButton.ActualHeight});
            var slot=System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(RefreshGlyph);var pixelTolerance=1/VisualTreeHelper.GetDpi(RefreshGlyph).DpiScaleY;geometry.Add(new{State="focused-content-slot",slot.Width,slot.Height,DeclaredWidth=RefreshGlyph.Width,DeclaredHeight=RefreshGlyph.Height});Require(idleSize==focusedSize&&RefreshGlyph.Width==19&&RefreshGlyph.Height==19&&focusedSize.Height>=19-pixelTolerance&&slot.Height>=19-pixelTolerance,$"Refresh focus preserves Uniform path geometry (idle {idleSize}, focused {focusedSize}; full content slot {slot.Width:0.###}×{slot.Height:0.###} DIP)");await Capture("refresh-keyboard-focus");Require(FocusCue.GetKeyboardMode(RefreshButton),"Synthetic keyboard modality enables the single neutral focus overlay");OnPointerInput(this,new MouseButtonEventArgs(Mouse.PrimaryDevice,0,MouseButton.Left));Require(!FocusCue.GetKeyboardMode(RefreshButton)&&RefreshGlyph.RenderSize==focusedSize,"Pointer input clears the keyboard-only cue without changing glyph geometry");await Capture("refresh-pointer-mode");
            var refresh=viewModel.RefreshAsync();await Task.Delay(150);await Capture("refresh-active");viewModel.CancelRefresh();await refresh;await Capture("refresh-cancelled");Require(refreshRotation is null,"Cancelled refresh removes rotation");Snapshot(MockupRows());viewModel.AllApps=true;
            var windows=Application.Current.Windows.Count;AboutButton.Focus();var about=ShowAboutAsync();await Idle();
            Require(Application.Current.Windows.Count==windows&&!ParentSurface.IsEnabled&&ModalLayer.IsVisible,"About stays within the dimmed parent with no new window");
            Require(currentModal!.CancelButton.IsKeyboardFocused,"Modal starts on safe Close");
            currentModal.CancelButton.MoveFocus(new(FocusNavigationDirection.Next));Require(!ParentSurface.IsKeyboardFocusWithin,"Forward Tab remains in the modal");
            currentModal.CancelButton.MoveFocus(new(FocusNavigationDirection.Previous));Require(!ParentSurface.IsKeyboardFocusWithin,"Reverse Tab remains in the modal");
            var searchBefore=SearchBox.IsKeyboardFocusWithin;var backgroundRefresh=viewModel.IsRefreshing;
            var source=PresentationSource.FromVisual(this)!;
            var f5=new KeyEventArgs(Keyboard.PrimaryDevice,source,0,Key.F5){RoutedEvent=Keyboard.PreviewKeyDownEvent};OnKeyDown(this,f5);
            Require(f5.Handled&&viewModel.IsRefreshing==backgroundRefresh&&!SearchBox.IsKeyboardFocusWithin,"Modal consumes background refresh/search shortcuts");
            await ownUpdates.CheckAsync();await Capture("about-parent");
            if(refinementOwn is not null){refinementOwn.HoldCheck=true;var checking=ownUpdates.CheckAsync();await Idle();Require(hostedAbout!.CancelButton.IsVisible&&!hostedAbout.CheckButton.IsEnabled,"About uses shared busy/cancel controller state");ownUpdates.Cancel();await checking;refinementOwn.HoldCheck=false;}
            var escape=new KeyEventArgs(Keyboard.PrimaryDevice,source,0,Key.Escape){RoutedEvent=Keyboard.PreviewKeyDownEvent};OnKeyDown(this,escape);await about;Require(AboutButton.IsKeyboardFocused&&ParentSurface.IsEnabled,"Escape closes About and restores its invoker");
            var original=MockupRows()[0];var canvascraft=original with{Installed=original.Installed with{Identity="fixture-CanvasCraft",Name="CanvasCraft",Publisher="CanvasCraft Team",InstalledVersion="1.8.2",Scope="machine",Architecture=null,ProductCode="canvascraft_is1",CatalogPackageId="CanvasCraft.CanvasCraft",InstallerType="inno"},Catalog=original.Catalog with{ProductPage=new("https://example.test/canvascraft-official"),Latest=original.Catalog.Latest! with{PackageId="CanvasCraft.CanvasCraft",Scope="machine",Architecture="unknown",InstallerType="inno"}}};
            var greatest=canvascraft.Catalog.Latest! with{Version="8.2.7.43009"};var selected=greatest with{Version="1.8.4"};
            var proof=new NativeUpdateTargetProof(greatest,selected,canvascraft.Installed.Identity,"1.8.2","1.8.2","machine",true,VersionRelation.Greater,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow);
            var nativeReview=new AppUpdateReview(canvascraft with{Catalog=canvascraft.Catalog with{Latest=selected,NativeTargetProof=proof}},"CanvasCraft Team",[],[],false,DateTimeOffset.UtcNow);
            var singleBackend=new OwnerSingleBackend(nativeReview);var oneTask=ReviewAndApplyAppUpdateAsync(canvascraft,new(singleBackend));await WaitFor("Review update");var one=currentModal!;Require(one.Acceptances.Count==0&&one.ConfirmButton.IsEnabled&&one.CancelButton.IsKeyboardFocused,"Ordinary update has one review with safe Cancel focus and no checkbox");
            var selectedCard=Card(one);
            Require(selectedCard.Installed.Text=="1.8.2"&&selectedCard.Target.Text=="1.8.4"&&selectedCard.Diagnostics.Text.Length==0,
                "The review shows only the target selected for CanvasCraft");
            await Capture("canvascraft-single-confirmation");
            selectedCard.Disclosure.IsChecked=true;
            selectedCard.Technical.IsExpanded=true;
            Require(selectedCard.Diagnostics.Text.Contains("catalog latest: 8.2.7.43009"),"The catalog maximum remains available in technical details");
            one.ConfirmButton.Focus();
            var yesKey=new KeyEventArgs(Keyboard.PrimaryDevice,source,0,Key.Enter){RoutedEvent=Keyboard.PreviewKeyDownEvent};
            OnKeyDown(this,yesKey);
            Require(yesKey.Handled,"Focused Update accepts Enter exactly once");
            await FinishResults("Update complete");
            await oneTask;
            Require(singleBackend.Applies==1&&singleBackend.Preparations==2&&!ModalActive,"Single update revalidates without a second review");
            var claude=ModalContent.Update(nativeReview with{Row=nativeReview.Row with{Installed=nativeReview.Row.Installed with{Name="Claude"}}});
            Require(claude.Heading=="Review update"&&Card(claude).AppTitle.Text=="Claude"&&claude.Acceptances.Count==0,"No generic checkbox for Claude");
            // Explicit plausible inert EA facts, not observed PC/SDK versions or an installer migration claim.
            var eaInstalled=new InstalledApp("fixture-EAApp-machine","EA app","Electronic Arts (inert fixture)","13.0.0.0","x64","machine","",["Explicit inert EA fixture"])
                {ProductCode="{EAEAEAEA-0000-0000-0000-000000000001}",CatalogPackageId="ElectronicArts.EADesktop",InstallerType="exe"};
            var eaTarget=new ReleaseMetadata(ManifestResolver.PublicSourceId,"ElectronicArts.EADesktop","13.0.1.0","","x64","exe",null){Scope="machine",IsApplicable=true};
            var eaProof=new NativeUpdateTargetProof(eaTarget,eaTarget,"fixture-EAApp-machine","13.0.0.0","13.0.0.0","machine",true,VersionRelation.Greater,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow);
            var eaRow=new AppRow(eaInstalled,new(MatchConfidence.High,CheckOutcome.Success,eaTarget,VersionRelation.Greater,DateTimeOffset.UtcNow,"Explicit inert EA-shaped native target; no actual PC or SDK observation."){NativeTargetProof=eaProof},AppStatus.UpdateAvailable,false);
            var eaReview=new AppUpdateReview(eaRow,eaInstalled.Publisher,[],[],false,DateTimeOffset.UtcNow);var eaBackend=new OwnerSingleBackend(eaReview);
            var eaTask=ReviewAndApplyAppUpdateAsync(eaRow,new(eaBackend));await WaitFor("Review update");var eaModal=currentModal!;
            Require(eaRow.Installed.Identity=="fixture-EAApp-machine"&&eaProof.SelectedTarget.SourceId==ManifestResolver.PublicSourceId&&eaProof.SelectedTarget.PackageId=="ElectronicArts.EADesktop"&&eaProof.SelectedTarget.Version=="13.0.1.0"&&Card(eaModal).Installed.Text=="13.0.0.0"&&Card(eaModal).Target.Text=="13.0.1.0"&&!Text(eaModal).Contains("CanvasCraft"),"Explicit inert EA identity/source/native version reaches the production ordinary presenter");
            Require(eaModal.Acceptances.Count==0&&eaModal.ConfirmButton.Content.ToString()=="Update"&&eaModal.CancelButton.Content.ToString()=="Cancel"&&eaModal.CancelButton.IsKeyboardFocused,"EA native target has one review with safe Cancel and no ordinary checkbox");await Capture("ea-single-confirmation");eaModal.ConfirmButton.RaiseEvent(new(Button.ClickEvent));await FinishResults("Update complete");await eaTask;
            Require(eaBackend.Preparations==2&&eaBackend.Applies==1&&eaBackend.AppliedReview?.Row.Catalog.Latest?.Version=="13.0.1.0"&&eaBackend.AppliedReview.Row.Installed.Identity=="fixture-EAApp-machine"&&eaBackend.AppliedReview.Row.Catalog.Latest.SourceId==ManifestResolver.PublicSourceId&&!ModalActive,"EA exact target is revalidated and applied through one ordinary confirmation");
            var diagnosticFailure=AppUpdatePreparationFailure.FromException(new InvalidOperationException("Reviewed catalog8.2.7 target differs from native1.8.4."),AppUpdatePreparationStage.NativeApplicability,[new(AppUpdatePreparationStage.NativeApplicability,DateTimeOffset.UtcNow,"Synthetic native tuple",NativeStatus:"Ok",NativeUpdateAvailable:true,NativeDefault:selected)]);
            var singleFailures=new List<object>();
            // Throw at the inert backend boundary; exercise the production handler, not a hand-built result.
            foreach(var failureAt in new[]{1,2})
            {
                var originalFailureRow=canvascraft with{Catalog=canvascraft.Catalog with{ProductPage=new("https://publisher.example/")}};
                var throwingReview=nativeReview with{Row=nativeReview.Row with{Catalog=nativeReview.Row.Catalog with{ProductPage=new("https://example.test/replacement-row")}}};
                var typedFailure=diagnosticFailure with{Detail="Synthetic failure detail; https://example.test/exception-page must not authorize a link."};
                var throwingBackend=new OwnerSingleBackend(throwingReview){Failure=typedFailure,FailureAt=failureAt};
                var failureTask=ReviewAndApplyAppUpdateAsync(originalFailureRow,new(throwingBackend));
                if(failureAt==2){await WaitFor("Review update");Require(currentModal!.Acceptances.Count==0,"Repeated single preparation still follows one ordinary review");currentModal.ConfirmButton.RaiseEvent(new(Button.ClickEvent));}
                if(failureAt==1){await failureTask;BatchResultsButton.RaiseEvent(new(Button.ClickEvent));}
                await WaitFor("Update needs attention");var modal=currentModal!;var outcome=lastBatchResult!.Items.Single();
                Require(ReferenceEquals(outcome.Row,originalFailureRow)&&ReferenceEquals(outcome.PreparationFailure,typedFailure)
                    &&outcome.Disposition==BatchItemDisposition.Blocked,$"Single typed preparation failure {failureAt} preserves the original row and structured outcome");
                Card(modal).Disclosure.IsChecked=true;var details=Card(modal).Technical;Require(!details.IsExpanded&&!Text(modal).Contains("Managed code:"),$"Single failure {failureAt} begins concise with collapsed diagnostics");
                details.IsExpanded=true;await Idle();Require(Text(modal).Contains("Stage: NativeApplicability")&&Text(modal).Contains("Native default: 1.8.4")
                    &&Text(modal).Contains("Managed code: 0x80131509")&&!Text(modal).Contains("Native HRESULT: 0x80131509"),$"Single failure {failureAt} exposes native target and separates managed versus native codes");
                Uri? activated=null;var actionContent=ModalContent.Results(lastBatchResult,page=>activated=page);
                Card(actionContent).Options.Children.OfType<Button>().Single(button=>System.Windows.Automation.AutomationProperties.GetName(button).StartsWith("Open verified official page for",StringComparison.Ordinal)).RaiseEvent(new(Button.ClickEvent));
                Require(activated?.AbsoluteUri=="https://publisher.example/"&&throwingBackend.Applies==0&&throwingBackend.Preparations==failureAt,
                    $"Single failure {failureAt} opens only the original evidence-bound official page and never Apply");
                singleFailures.Add(new{FailureAt=failureAt,Preparations=throwingBackend.Preparations,Applies=throwingBackend.Applies,Disposition=outcome.Disposition.ToString(),OriginalOfficialPage=activated!.AbsoluteUri,OriginalRowPreserved=ReferenceEquals(outcome.Row,originalFailureRow),Stage=outcome.PreparationFailure!.Stage.ToString()});
                CompleteModal(false);await failureTask;
            }
            var mixed=new[]{BatchItemDisposition.Updated,BatchItemDisposition.Failed,BatchItemDisposition.Blocked,BatchItemDisposition.FinishedUnverified,
                BatchItemDisposition.Cancelled,BatchItemDisposition.NeedsReview,BatchItemDisposition.Updated,BatchItemDisposition.Blocked}
                .Select((disposition,i)=>new BatchItemOutcome(original with{Installed=original.Installed with{Identity=$"mixed-{i}",Name=$"Mixed app {i+1}"}},disposition,"Synthetic mixed outcome")).ToArray();
            var mixedContent=ModalContent.Results(new(mixed,4,true),_=>{});
            var statuses=mixedContent.Body.Children.OfType<UpdateAppCard>().Select(x=>x.Outcome.Text).ToArray();
            var summary=mixedContent.Heading+" "+string.Join(", ",statuses);
            Require(mixedContent.Heading=="2 of 8 apps updated"&&statuses.Length==8&&statuses.Count(x=>x=="Updated")==2
                &&statuses.Count(x=>x=="Failed")==1&&statuses.Count(x=>x=="Couldn\u2019t start")==2
                &&statuses.Contains("Unverified")&&statuses.Contains("Check needed")&&statuses.Contains("Review again"),
                "Each outcome appears once, including cancellation without completion evidence");
            var failedContent=ModalContent.Results(new([new(canvascraft,BatchItemDisposition.Blocked,diagnosticFailure.Message,PreparationFailure:diagnosticFailure)],0,false),OpenUri);var failedTask=ShowModalAsync(failedContent);await Idle();var errorDetails=Card(failedContent).Technical;Require(!errorDetails.IsExpanded&&!Text(failedContent).Contains("0x80131509"),"Preparation failure keeps technical details collapsed by default");await Capture("preparation-failure-collapsed");Card(failedContent).Disclosure.IsChecked=true;errorDetails.IsExpanded=true;await Idle();await Capture("preparation-failure-expanded");Require(Text(failedContent).Contains("Managed code: 0x80131509")&&Text(failedContent).Contains("NativeApplicability")&&Text(failedContent).Contains("Native default: 1.8.4")&&!Text(failedContent).Contains("Native HRESULT: 0x80131509"),"Expanded failure separates managed code from actual native status and tuple");CompleteModal(false);await failedTask;
            var legal=ModalContent.Legal("Terms for fixture app",[new("Actual fixture terms",string.Join(" ",Enumerable.Repeat("Terms text remains scrollable while safe actions stay visible.",100)),"https://example.test/terms")]);var legalTask=ShowModalAsync(legal);await Idle();Require(!legal.ConfirmButton.IsEnabled&&legal.Acceptances.Values.Single().IsChecked!=true,"Actual legal terms begin unaccepted");await Capture("legal-scrollable");CompleteModal(false);Require(!await legalTask,"Declining terms grants no acceptance");
            var queueRows=Enumerable.Range(0,22).Select(i=>original with{Installed=original.Installed with{Identity=$"fixture-{i}",ProductCode=$"fixture-{i}",Name=$"Application {i+1:00}"}}).ToArray();Snapshot(queueRows);
            var backend=new OwnerQueueBackend();
            var queueTask=ReviewAndApplyBatchAsync(new(backend));
            await WaitFor("Review 17 updates");
            Require(currentModal!.Acceptances.Count==0 && currentModal.ConfirmButton.Content.ToString()=="Update 17 apps"
                && currentModal.Body.Children.OfType<UpdateAppCard>().Count()==17,"Only the 17 prepared targets appear in the update count");
            await Capture("batch-22-confirmation");
            currentModal.ConfirmButton.RaiseEvent(new(Button.ClickEvent));
            await FinishResults("17 apps updated","batch-results");
            await queueTask;
            Require(lastBatchResult?.Items.Count==22 && backend.Applies==17 && backend.Preparations.Keys.Count==22,
                "All original rows receive outcomes and independent failures do not stop other updates");
            Require(lastBatchResult!.Items.Count(x=>x.Disposition==BatchItemDisposition.Blocked)==5,"Five preparation failures remain useful final outcomes");

            Snapshot(queueRows.Take(2).ToArray());
            var legalBackend=new OwnerQueueBackend{RequireTerms=true};
            var legalQueue=ReviewAndApplyBatchAsync(new(legalBackend));
            await WaitFor("Review 2 updates");
            Require(!currentModal!.ConfirmButton.IsEnabled && currentModal.Acceptances.Count==1,"Terms must be accepted before updating");
            CompleteModal(false);
            await legalQueue;
            Require(legalBackend.Applies==0,"Canceling the review starts no updates");

            Snapshot(queueRows.Take(2).ToArray());
            var blockedBackend=new OwnerQueueBackend{AllBlocked=true};
            var blockedQueue=ReviewAndApplyBatchAsync(new(blockedBackend));
            await WaitFor("No updates ready");
            Require(!currentModal!.ConfirmButton.IsEnabled && currentModal.ConfirmButton.Visibility==Visibility.Collapsed,
                "A fully blocked group cannot be approved");
            await Capture("batch-all-blocked-results");
            CompleteModal(false);
            await blockedQueue;
            Require(lastBatchResult!.Items.Count==2 && lastBatchResult.Items.All(x=>x.Disposition==BatchItemDisposition.Blocked)
                && blockedBackend.Applies==0,"Closing a blocked group preserves the outcomes");

            Snapshot(queueRows.Take(2).ToArray());
            var changedBackend=new OwnerQueueBackend{ChangeTarget=true};
            var changedQueue=ReviewAndApplyBatchAsync(new(changedBackend));
            await WaitFor("Review 2 updates");
            currentModal!.ConfirmButton.RaiseEvent(new(Button.ClickEvent));
            await FinishResults("0 of 2 apps updated");
            await changedQueue;
            Require(changedBackend.Applies==0 && lastBatchResult!.Items.All(i=>i.Disposition==BatchItemDisposition.NeedsReview),
                "A changed target is never silently approved");

            Snapshot(queueRows.Take(2).ToArray());
            var changedTermsBackend=new OwnerQueueBackend{RequireTerms=true,ChangeTerms=true};
            var changedTermsQueue=ReviewAndApplyBatchAsync(new(changedTermsBackend));
            await WaitFor("Review 2 updates");
            currentModal!.Acceptances.Values.Single().IsChecked=true;
            currentModal.ConfirmButton.RaiseEvent(new(Button.ClickEvent));
            await FinishResults("1 of 2 apps updated","batch-changed-terms-results");
            await changedTermsQueue;
            Require(changedTermsBackend.Applies==1 && lastBatchResult!.Items.Count==2
                && lastBatchResult.Items[0].Disposition==BatchItemDisposition.NeedsReview
                && lastBatchResult.Items[1].Disposition==BatchItemDisposition.Updated,"Changed terms require a fresh decision for that app");
            // Close safety is exercised while an inert operation holds the same lifetime gate.
            viewModel.SetAppUpdateBusy(true);var closing=new System.ComponentModel.CancelEventArgs();OnClosing(this,closing);await WaitFor("Close the update monitor?");Require(closing.Cancel&&!allowMonitorClose&&currentModal!.CancelButton.IsKeyboardFocused,"Active-operation close waits for safe default No");await Capture("held-operation-close");CompleteModal(false);await Idle();Require(!allowMonitorClose&&IsVisible&&viewModel.IsUpdatingApp,"Declining monitor close preserves the held operation");viewModel.SetAppUpdateBusy(false);
            Snapshot(MockupRows());await Capture("owner-final");
            File.WriteAllText(Path.Combine(directory,"owner-ui-result.json"),JsonSerializer.Serialize(new{Passed=true,Profile=app.OwnerUiProfile,Checks=checks,Frames=frames,RefreshGeometry=geometry,FakeApplyOperations=backend.Applies+legalBackend.Applies+singleBackend.Applies+eaBackend.Applies+changedTermsBackend.Applies,SinglePreparationFailures=singleFailures,MixedResultSummary=summary,EaFixture=new{Synthetic=true,InstalledIdentity=eaInstalled.Identity,eaInstalled.ProductCode,eaInstalled.Scope,eaInstalled.Architecture,InstalledVersion=eaInstalled.InstalledVersion,SourceId=eaTarget.SourceId,PackageId=eaTarget.PackageId,NativeTarget=eaTarget.Version,Preparations=eaBackend.Preparations,Applies=eaBackend.Applies},FixtureComposition="Mockup inventory/resolver, inert app backend and own controller; no production composition",PhysicalInputNarratorDpi="Pending owner QA; traversal and routed keys are programmatic",ActualWindows=Application.Current.Windows.Count,NoMagicReset=true,ActualWidth,ActualHeight,MinWidth,MinHeight,DpiScale=VisualTreeHelper.GetDpi(this).DpiScaleX,PixelWidth=Math.Ceiling(ActualWidth*VisualTreeHelper.GetDpi(this).DpiScaleX),PixelHeight=Math.Ceiling(ActualHeight*VisualTreeHelper.GetDpi(this).DpiScaleY)},new JsonSerializerOptions{WriteIndented=true}));Close();
        }
        catch(Exception error){File.WriteAllText(Path.Combine(directory,"owner-ui-result.json"),JsonSerializer.Serialize(new{Passed=false,Profile=app.OwnerUiProfile,Checks=checks,Frames=frames,ActualWidth,ActualHeight,RequestedWidth=Width,RequestedHeight=Height,MinWidth,MinHeight,RefreshGeometry=geometry,Trace=naturalMagicTrace,Error=error.ToString()},new JsonSerializerOptions{WriteIndented=true}));CompleteModal(false);app.Shutdown(1);}
    }
    private sealed class OwnerSingleBackend(AppUpdateReview prepared):IAppUpdateBackend
    {
        public int Applies,Preparations,FailureAt;public AppUpdateReview? AppliedReview;public AppUpdatePreparationFailure? Failure;
        public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct){ct.ThrowIfCancellationRequested();if(row.Installed.Identity!=prepared.Row.Installed.Identity||row.Installed.ProductCode!=prepared.Row.Installed.ProductCode||row.Installed.Scope!=prepared.Row.Installed.Scope||row.Catalog.Latest?.SourceId!=prepared.Row.Catalog.Latest?.SourceId||row.Catalog.Latest?.PackageId!=prepared.Row.Catalog.Latest?.PackageId)throw new InvalidOperationException("Inert single backend received another installed identity or native source/package.");Preparations++;if(Preparations==FailureAt&&Failure is not null)throw new AppUpdatePreparationException(Failure);return Task.FromResult(prepared with{CreatedAt=DateTimeOffset.UtcNow});}
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct){ct.ThrowIfCancellationRequested();if(review.Fingerprint!=prepared.Fingerprint)throw new InvalidOperationException("Inert single backend received an unconfirmed target.");AppliedReview=review;Applies++;return Task.FromResult(new AppUpdateResult(true,"Verified inert fixture update.","Ok"));}
    }
    private sealed class OwnerQueueBackend:IAppUpdateBackend
    {
        public int Applies;public bool RequireTerms,ChangeTarget,ChangeTerms,AllBlocked;public Dictionary<string,int> Preparations=[];
        public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? terms,CancellationToken ct)
        {ct.ThrowIfCancellationRequested();Preparations[row.Installed.Identity]=Preparations.GetValueOrDefault(row.Installed.Identity)+1;var i=int.Parse(row.Installed.Identity[8..]);if(AllBlocked||i>=17)throw new InvalidOperationException("The fixture installation could not be prepared. Use its official page.");if(ChangeTarget&&Preparations[row.Installed.Identity]>1)row=row with{Catalog=row.Catalog with{Latest=row.Catalog.Latest! with{Version="9.0"}}};return Task.FromResult(new AppUpdateReview(row,row.Installed.Publisher!,[],RequireTerms&&i==0?[new("Fixture terms",ChangeTerms&&Preparations[row.Installed.Identity]>1?"Changed legal text after ordinary queue consent.":"Explicit legal acceptance required.","https://example.test/terms")]:[],false,DateTimeOffset.UtcNow));}
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
        {ct.ThrowIfCancellationRequested();Applies++;progress.Report(new(AppUpdatePhase.Finished));return Task.FromResult(new AppUpdateResult(true,"Verified inert fixture update.","Ok"));}
    }
}
