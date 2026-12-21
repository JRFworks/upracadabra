using Upracadabra.Core.AppUpdates;
using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Upracadabra.Core.Catalog;

namespace Upracadabra.App;
public partial class MainWindow
{
    // Explicit isolated fixture only. No OS input, production inventory or installer execution.
    private async Task RunOwnerSurfaceDiagnosticAsync()
    {
        var directory=smokeDirectory!;Directory.CreateDirectory(directory);
        var checks=new List<string>();var tips=new List<object>();var sweeps=new List<object>();
        void Check(bool value,string text)=>checks.Add((value?"PASS: ":"FAIL: ")+text);
        IEnumerable<DependencyObject> Children(DependencyObject root)
        {yield return root;for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)foreach(var item in Children(VisualTreeHelper.GetChild(root,i)))yield return item;}
        async Task Idle()=>await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        try
        {
            viewModel.SetSnapshot(new(MockupRows(),[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));viewModel.AllApps=true;
            await Task.Delay(900);await Idle();StopHeaderMagic();
            var sourceDpi=VisualTreeHelper.GetDpi(this).DpiScaleX;
            var artwork=(ImageBrush)ApprovedHeaderArtwork.OpacityMask;
            var bounds=LogoStage.TransformToAncestor(ParentSurface).TransformBounds(new Rect(LogoStage.RenderSize));
            Check(artwork.ImageSource.Width>0&&artwork.Stretch==Stretch.Uniform,"Original wordmark image loaded without distortion");
            Check(bounds.Left>=0&&bounds.Right<ParentSurface.ActualWidth-110&&bounds.Bottom<=NativeConstellation.ActualHeight,"The wordmark and tagline fit beside window tools");
            sweeps.Add(new{bounds.Left,bounds.Right,bounds.Bottom,sourceDpi});
            var targets=Children(ApplicationsGrid).OfType<FrameworkElement>().Where(x=>x.IsVisible&&x.ToolTip is string text&&!string.IsNullOrWhiteSpace(text)).Take(6)
                .Concat(new FrameworkElement[]{SearchBox,RefreshButton}).ToArray();
            Check(targets.Length>=5,"Actual table/search/refresh controls supply nonempty mounted tooltip content");
            var tipIndex=0;
            foreach(var target in targets)
            {
                var tooltip=new ToolTip{Content=target.ToolTip,PlacementTarget=target,Placement=PlacementMode.Relative,HorizontalOffset=0,VerticalOffset=target.ActualHeight,IsOpen=true};
                await Idle();tooltip.UpdateLayout();await Idle();
                var blocks=Children(tooltip).OfType<TextBlock>().Where(x=>!string.IsNullOrWhiteSpace(x.Text)).ToArray();
                Check(blocks.All(x=>x.TextWrapping==TextWrapping.Wrap),$"Tooltip {tipIndex} wraps long actual text within the popup");
                var foreground=blocks.FirstOrDefault()?.Foreground as SolidColorBrush;var background=tooltip.Background as SolidColorBrush;
                var contrast=foreground is null||background is null?0:OwnerSurfaceContrast(foreground.Color,background.Color);
                Check(tooltip.IsOpen&&tooltip.IsLoaded&&blocks.Length>0&&tooltip.ActualWidth>0,$"Tooltip {tipIndex} is a mounted, measured popup with actual text");
                Check(contrast>=4.5,$"Tooltip {tipIndex} actual text/background contrast ≥4.5 ({contrast:0.###})");
                tips.Add(new{Index=tipIndex,Target=target.GetType().Name,Text=string.Join("\n",blocks.Select(x=>x.Text)),Foreground=foreground?.Color.ToString(),Background=background?.Color.ToString(),Contrast=contrast,Width=tooltip.ActualWidth,Height=tooltip.ActualHeight});
                if(tipIndex<2)SaveOwnerSurfaceVisual(tooltip,Path.Combine(directory,$"tooltip-{tipIndex}.png"));
                tooltip.IsOpen=false;tipIndex++;
            }
            var cases=await IndependentProviderUiFixtures.CreateCasesAsync();
            var references=cases.Where(x=>RowPresentation.IsIndependentReference(x.Row)).ToArray();
            Check(references.Length>0,"Representative independent reference fixtures remain available");
            var converter=new RowConverter();
            foreach(var item in references)
            {
                var row=item.Row;var text=RowPresentation.Status(row,DateTimeOffset.UtcNow);
                Check(!text.Contains("Latest stable reference")&&!text.Contains("Latest release reference"),$"{item.Name}: visible status contains no noisy reference caption");
                Check(!RowPresentation.CanSayUpToDate(row,DateTimeOffset.UtcNow),$"{item.Name}: reference uncertainty never becomes equality");
                Check(RowPresentation.VersionTip(row).Contains("comparison unavailable")&&RowDetailsFormatter.Format(row).Contains("comparison unavailable"),$"{item.Name}: truthful comparison limits remain available");
                var canAct=(Visibility)converter.Convert(row,typeof(Visibility),"ApplyVisible",CultureInfo.InvariantCulture)==Visibility.Visible
                    ||(Visibility)converter.Convert(row,typeof(Visibility),"PageActionVisible",CultureInfo.InvariantCulture)==Visibility.Visible;
                if(canAct&&!row.IsStale&&row.Status!=AppStatus.CheckFailed)
                    Check((Visibility)converter.Convert(row,typeof(Visibility),"StatusNoApplyVisible",CultureInfo.InvariantCulture)==Visibility.Collapsed,$"{item.Name}: active action has no duplicate status row");
            }
            SaveWindowScreenshot(this,Path.Combine(directory,"surface-final.png"));
            // Hold actual preparation across dispatcher turns, using only an inert backend.
            var preparationRows=MockupRows().Where(x=>Upracadabra.Core.AppUpdates.AppUpdateEligibility.CanReview(x,DateTimeOffset.UtcNow)).Take(2).ToArray();
            if(preparationRows.Length!=2)throw new InvalidOperationException("Expected two eligible synthetic preparation rows.");
            viewModel.SetSnapshot(new(preparationRows,[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
            async Task WaitSurface(Func<bool> condition)
            {for(var i=0;i<100;i++){await Idle();if(condition())return;await Task.Delay(20);}throw new InvalidOperationException("Held preparation UI did not reach the expected state.");}
            var held=new OwnerSurfaceHeldBackend();var heldQueue=ReviewAndApplyBatchAsync(new(held));
            await held.FirstSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));await WaitSurface(()=>AppUpdateMessage.Text.Contains("1 of 2"));
            Check(AppUpdateMessage.Text.StartsWith("Getting ready\u2026")&&CancelAppUpdateButton.Content.ToString()=="Cancel"
                &&AppUpdateBanner.IsVisible&&CancelAppUpdateButton.IsEnabled&&held.Applies==0,"Actual held preparation shows Getting ready, Cancel and original position1of2 before consent");
            held.ReleaseFirst.SetResult();await held.SecondSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));await WaitSurface(()=>AppUpdateMessage.Text.Contains("2 of 2"));
            Check(AppUpdateMessage.Text.Contains(preparationRows[1].Installed.Name)&&held.Applies==0,"Actual held second item reports its name and original full position2of2");
            held.ReleaseSecond.SetResult();await WaitSurface(()=>ModalActive);
            Check(AppUpdateBanner.Visibility==Visibility.Collapsed&&!AppUpdateProgressBar.IsIndeterminate&&held.Applies==0,
                "Prepared queue stops the banner/indeterminate animation while awaiting actual Yes/No review");
            CompleteModal(false);await heldQueue.WaitAsync(TimeSpan.FromSeconds(5));
            Check(held.Applies==0&&!viewModel.IsUpdatingApp,"Declining the held queue review starts no inert Apply and releases the operation gate");
            viewModel.SetSnapshot(new(preparationRows,[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
            var cancelled=new OwnerSurfaceHeldBackend();var cancelledQueue=ReviewAndApplyBatchAsync(new(cancelled));
            await cancelled.FirstSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));await WaitSurface(()=>AppUpdateMessage.Text.Contains("1 of 2"));
            CancelAppUpdateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await cancelledQueue.WaitAsync(TimeSpan.FromSeconds(5));
            Check(cancelled.Prepared==1&&cancelled.Applies==0&&!viewModel.IsUpdatingApp&&AppUpdateBanner.Visibility==Visibility.Collapsed,
                "Actual Cancel during held preparation stops before item2 or any Apply and dismisses its inactive banner");
            viewModel.SetSnapshot(new(preparationRows.Take(1).ToArray(),[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
            var packageTerms=new OwnerSurfaceTermsBackend();var termsQueue=ReviewAndApplyBatchAsync(new(packageTerms));
            await WaitSurface(()=>ModalActive&&currentModal!.Acceptances.Count==0);
            currentModal!.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitSurface(()=>currentModal?.Acceptances.Count==1);await Task.Delay(50);await Idle();
            Check(AppUpdateBanner.Visibility==Visibility.Collapsed&&!AppUpdateProgressBar.IsIndeterminate&&packageTerms.Applies==0,
                "Actual package-terms consent pauses preparation banner and queued indeterminate progress");
            Check(activeUpdateProgress is not null&&!activeUpdateProgress.IsVisible&&!activeUpdateProgress.Progress.IsIndeterminate,
                "Actual package-terms consent suspends the new active progress surface and its indeterminate state");
            CompleteModal(false);await WaitSurface(()=>ModalActive&&currentModal!.Acceptances.Count==0&&currentModal.CancelButton.Content.ToString()=="Close");
            CompleteModal(false);await termsQueue.WaitAsync(TimeSpan.FromSeconds(5));
            Check(packageTerms.Applies==0,"Declining actual package terms starts no inert Apply");
            var aboutNotices=ShowAboutAsync();await WaitSurface(()=>currentModal?.Heading=="About Upracadabra!");await Idle();
            Check(new System.Windows.Documents.TextRange(hostedAbout!.CopyrightNotice.ContentStart,
                hostedAbout.CopyrightNotice.ContentEnd).Text=="© 2026 JRF Works, LLC","About retains project copyright");
            hostedAbout.LicenseLink.RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
            await WaitSurface(()=>currentModal?.Heading=="License");await Idle();
            var projectLicense=currentModal!.Body.Children.OfType<TextBox>().Single();
            Check(projectLicense.IsReadOnly&&projectLicense.Text==Upracadabra.Core.BundledLegalDocuments.License,
                "About License opens the complete authoritative MIT license offline");
            Check(currentModal.CancelButton.IsKeyboardFocused&&!ParentSurface.IsEnabled,"License keeps safe Close focus and the dimmed parent");
            CompleteModal(false);await WaitSurface(()=>currentModal?.Heading=="About Upracadabra!");
            hostedAbout!.ThirdPartyLink.RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
            await WaitSurface(()=>currentModal?.Heading=="Third-party notices");await Idle();
            var bundled=currentModal!.Body.Children.OfType<TextBox>().Single();
            Check(bundled.IsReadOnly&&bundled.Text==BundledThirdPartyNotices.Text&&bundled.Text.Contains("YamlDotNet-18.1.0")&&bundled.Text.Contains("WinGet-1.29.380-NOTICE"),
                "About opens complete bundled third-party texts offline in a read-only shared modal");
            Check(currentModal.CancelButton.IsKeyboardFocused&&!ParentSurface.IsEnabled,"Bundled notices keep safe Close focus and dim the same parent");
            CompleteModal(false);await WaitSurface(()=>currentModal?.Heading=="About Upracadabra!");CompleteModal(false);await aboutNotices;
            Check(!ModalActive&&ParentSurface.IsEnabled,"Closing bundled notices returns to About, then restores the parent without a browser");
            // All compatibility scenarios use the exact production presenter and
            // neutral metadata. These checks never configure a production backend.
            foreach(var decision in CompatibilityPreviewFixtures.Scenarios())
            {
                var compatibility=ModalContent.Compatibility(decision);
                var pending=ShowModalAsync(compatibility);await Idle();
                Check(currentModal==compatibility&&!ParentSurface.IsEnabled&&compatibility.CancelButton.IsKeyboardFocused,
                    $"Generic {decision.AppName} decision starts on safe Keep within the dimmed parent");
                var paragraphs=compatibility.Body.Children.OfType<TextBlock>().Select(x=>x.Text).ToArray();
                Check(paragraphs.Any(x=>x.Contains(decision.Target.Version))&&paragraphs.Any(x=>x.Contains("unknown",StringComparison.OrdinalIgnoreCase)),
                    $"Generic {decision.AppName} presenter retains the target version and unknown impact coverage");
                Check(compatibility.Body.Children.OfType<Expander>().All(x=>!x.IsExpanded)&&!decision.CanExecute,
                    $"Generic {decision.AppName} evidence is optional and grants no execution authority");
                await Idle();SaveWindowScreenshot(this,Path.Combine(directory,$"generic-compatibility-{decision.AppName.ToLowerInvariant()}.png"));CompleteModal(false);await pending;
            }
            var uncertainNative=new AppUpdateResult(false,"No terminal receipt","Uncertain"){ReconciliationRequired=true};
            var noMutationNative=new AppUpdateResult(false,"Cancelled before start. No installer started.","Cancelled"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
            var recoveryResult=new BatchUpdateResult([
                new(MockupRows()[0],BatchItemOutcome.Classify(uncertainNative),uncertainNative.Message,uncertainNative),
                new(MockupRows()[1],BatchItemOutcome.Classify(noMutationNative),noMutationNative.Message,noMutationNative)],1,false);
            var recoveryModal=ModalContent.Results(recoveryResult,_=>throw new InvalidOperationException("Fixture must not open external pages."));
            var recoveryPending=ShowModalAsync(recoveryModal);await Idle();
            var recoveryText=Children(recoveryModal.Body).OfType<TextBlock>().Select(x=>x.Text).ToArray();
            Check(recoveryModal.Heading=="Check update status"&&recoveryText.Any(x=>x.Contains("may still be running")),"Uncertain operation does not claim updates finished and explains possible running work");
            Check(recoveryText.Any(x=>x=="Cancelled before start. No installer started."),"Definitive pre-handoff cancellation says no installer started");
            Check(recoveryText.Any(x=>x=="0 of 2 apps updated."),"Recovery results do not turn cancellation or uncertainty into updated counts");
            Check(recoveryModal.CancelButton.IsKeyboardFocused&&!ParentSurface.IsEnabled,"Recovery status keeps safe Close focus in the shared parent");
            SaveWindowScreenshot(this,Path.Combine(directory,"uncertain-and-no-mutation-results.png"));CompleteModal(false);await recoveryPending;
            viewModel.SetSnapshot(new(preparationRows.Take(1).ToArray(),[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
            var heldApply=new OwnerSurfaceHeldApplyBackend();var applyingQueue=ReviewAndApplyBatchAsync(new(heldApply));
            await WaitSurface(()=>ModalActive);currentModal!.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await heldApply.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));await WaitSurface(()=>activeUpdateProgress?.Status.Text=="Installing.");await Idle();
            Check(!ModalActive&&ModalLayer.IsVisible&&!ParentSurface.IsEnabled&&activeUpdateProgress!.Stop.IsKeyboardFocused,
                "Active progress uses a distinct shared-parent surface with safe focused Stop and no waiting-decision flag");
            Check(activeUpdateProgress!.Item.Text.Contains("1 of 1")&&activeUpdateProgress.Percent.Text=="72%"&&activeUpdateProgress.Progress.Value==72,
                "Actual held synthetic Apply reports original full count and supplied progress in the approved modal");
            await Idle();SaveWindowScreenshot(this,Path.Combine(directory,"active-progress-held.png"));activeUpdateProgress.Stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await Idle();
            Check(!activeUpdateProgress.Stop.IsEnabled&&lastBatchResult is null&&heldApply.Applies==1,
                "Stop waits for the running synthetic operation and cannot claim early success or start another copy");
            heldApply.Release.SetResult();await WaitSurface(()=>ModalActive&&currentModal?.Heading=="Updates finished");CompleteModal(false);await applyingQueue;
            Check(activeUpdateProgress is null&&heldApply.Applies==1,"Finishing the held operation removes the progress surface exactly once");
            var recheckStarts=0;
            System.ComponentModel.PropertyChangedEventHandler observeRefresh=(_,change)=>{if(change.PropertyName==nameof(MainWindowViewModel.IsRefreshing)&&viewModel.IsRefreshing)recheckStarts++;};
            viewModel.PropertyChanged+=observeRefresh;
            try
            {
                var recheckTask=ShowResultsAsync(new([new(preparationRows[0],BatchItemDisposition.Failed,"Synthetic failed result")],0,false));
                await WaitSurface(()=>currentModal?.Heading=="Updates finished");await Idle();
                var recheck=currentModal!.Body.Children.OfType<DockPanel>().SelectMany(row=>row.Children.OfType<Button>()).Single(button=>System.Windows.Automation.AutomationProperties.GetName(button)=="Check again");
                recheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await WaitSurface(()=>recheckStarts==1&&!viewModel.IsRefreshing&&currentModal?.Heading=="Updates finished");
                Check(recheckStarts==1&&!viewModel.IsUpdatingApp&&ModalActive&&heldApply.Applies==1,
                    "Actual Check again visibly rescans within results with no additional Apply");CompleteModal(false);await recheckTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally{viewModel.PropertyChanged-=observeRefresh;}
            // Review regressions use the actual shared results composition.
            var currentTime=DateTimeOffset.UtcNow;
            var appCopy=new Upracadabra.Core.Inventory.InstalledApp("review-fixture","CanvasCraft","Fixture publisher","1.0","x64","machine","stable",["synthetic"]){ProductCode="review-fixture-code",InstallerType="inno"};
            var available=new ReleaseMetadata(ManifestResolver.PublicSourceId,"Fixture.Review","2.0","stable","x64","wix",null){Scope="machine",SourceUpdatedAt=currentTime};
            var currentRow=new AppRow(appCopy,new(MatchConfidence.High,CheckOutcome.Success,available,VersionRelation.Greater,currentTime,"Exact fixture"){
                NativeBinding=new("winget",available.SourceId,available.PackageId,"stable",appCopy.Identity,"machine","x64",appCopy.ProductCode,null){InstalledVersion="1.0"},ProductPage=new("https://publisher.example/review")},AppStatus.UpdateAvailable,false);
            var refused=new AppUpdatePreparationFailure(AppUpdatePreparationStage.NativeApplicability,"Synthetic refusal","Exact synthetic native result",UpdateErrorOrigin.ManagedPolicy,null,null,
                [new(AppUpdatePreparationStage.NativeApplicability,currentTime,"Native availability",true,NativeUpdateAvailable:false,NativeDefault:available)]);
            var reviewOutcome=new BatchItemOutcome(currentRow,BatchItemDisposition.Blocked,"Synthetic blocked result",PreparationFailure:refused);
            foreach(var change in new[]{"version","identity","target","failed","stale","missing","duplicate"})
            {
                viewModel.SetSnapshot(new([currentRow],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
                var oldResult=ShowResultsAsync(new([reviewOutcome],0,false));await WaitSurface(()=>currentModal?.Heading=="Updates finished");await Idle();
                var reviewButton=Children(currentModal!).OfType<Button>().Single(button=>System.Windows.Automation.AutomationProperties.GetName(button)=="Review options");
                IReadOnlyList<AppRow> superseding=change switch{
                    "version"=>[currentRow with{Installed=appCopy with{InstalledVersion="2.0"}}],
                    "identity"=>[currentRow with{Installed=appCopy with{ProductCode="replacement-code"}}],
                    "target"=>[currentRow with{Catalog=currentRow.Catalog with{Latest=available with{Version="3.0"}}}],
                    "failed"=>[currentRow with{Catalog=currentRow.Catalog with{Outcome=CheckOutcome.Failed}}],
                    "stale"=>[currentRow with{IsStale=true}],"missing"=>[],_=>[currentRow,currentRow]};
                viewModel.SetSnapshot(new(superseding,[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));reviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitSurface(()=>ModalActive&&currentModal?.Heading!="Updates finished");
                Check(currentModal!.Heading==ModalContent.Error("").Heading && currentModal.Body.Children.OfType<TextBlock>().Any(text=>text.Text=="Check this app again to review current compatibility information."),$"Superseding {change} snapshot rejects a historical compatibility choice before display");
                CompleteModal(false);await WaitSurface(()=>currentModal?.Heading=="Updates finished");CompleteModal(false);await oldResult;
            }
            var goal=new UpdateProductGoal("fixture-review","2.0","stable",ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage};
            var boundDecision=new CompatibilityDecisionPolicy().Assess(currentRow,goal,refused,[],DateTimeOffset.UtcNow)!;
            viewModel.SetSnapshot(new([currentRow],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));var opened=0;
            var activeChoice=ShowCompatibilityAsync(currentRow,boundDecision,_=>opened++);await WaitSurface(()=>currentModal?.Heading=="CanvasCraft needs a choice");
            viewModel.SetSnapshot(new([currentRow with{Installed=appCopy with{InstalledVersion="2.0"}}],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
            currentModal!.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await activeChoice;
            Check(opened==0,"A superseding snapshot also blocks compatibility activation after the dialog opened");
            viewModel.SetSnapshot(new([currentRow],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));
            var freshChoice=ShowCompatibilityAsync(currentRow,boundDecision,_=>opened++);await WaitSurface(()=>currentModal?.Heading=="CanvasCraft needs a choice");
            currentModal!.ConfirmButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));await freshChoice;
            Check(opened==1,"A still-current exact snapshot permits the verified compatibility page");
            foreach(var expires in new[]{false,true})
            {
                viewModel.SetSnapshot(new([currentRow],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));var pageClock=new OwnerSurfaceClock{Now=DateTimeOffset.UtcNow};Uri? activated=null;
                var recovery=ShowResultsAsync(new([new(currentRow,BatchItemDisposition.Failed,"Synthetic failure")],0,false),uri=>activated=uri,pageClock);
                await WaitSurface(()=>currentModal?.Heading=="Updates finished");await Idle();currentModal!.Body.Children.OfType<Expander>().Single().IsExpanded=true;await Idle();
                var page=Children(currentModal!).OfType<Button>().SingleOrDefault(button=>System.Windows.Automation.AutomationProperties.GetName(button).StartsWith("Open verified official page for",StringComparison.Ordinal));
                Check(page is not null,"Production results preserve the evidence-bound official page alongside Check again");
                if(expires)pageClock.Now=pageClock.Now.AddHours(25);page?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(expires?activated is null:activated==currentRow.Catalog.ProductPage,expires?"Official-page activation rechecks expired original evidence":"Official-page activation opens only the original verified URI");
                CompleteModal(false);await recovery;
            }
            var passed=checks.All(x=>x.StartsWith("PASS: "));
            File.WriteAllText(Path.Combine(directory,"owner-surface-result.json"),JsonSerializer.Serialize(new{Passed=passed,Profile=((App)Application.Current).OwnerUiProfile,Checks=checks,Tooltips=tips,Sweeps=sweeps,ActualWidth,ActualHeight,ActualMonitorDpi=96*sourceDpi,DpiMatrix="Logical stroked geometry transformed to raster scale; Windows monitor/settings unchanged.",Composition="Isolated mockup/provider fixtures; no production inventory/network/app updates.",ProductionBackendConfigured=false,SyntheticApplyCalls=heldApply.Applies,PhysicalHover="Programmatically mounted actual popup; physical pointer hover remains owner acceptance."},new JsonSerializerOptions{WriteIndented=true}));
            ((App)Application.Current).Shutdown(passed?0:1);
        }
        catch(Exception error)
        {File.WriteAllText(Path.Combine(directory,"owner-surface-result.json"),JsonSerializer.Serialize(new{Passed=false,Checks=checks,Error=error.ToString()},new JsonSerializerOptions{WriteIndented=true}));((App)Application.Current).Shutdown(1);}
    }
    private static double OwnerSurfaceContrast(Color text,Color surface)
    {
        static double Channel(byte b){var s=b/255d;return s<=.04045?s/12.92:Math.Pow((s+.055)/1.055,2.4);}
        static double Luma(Color c)=>.2126*Channel(c.R)+.7152*Channel(c.G)+.0722*Channel(c.B);
        var first=Luma(text);var second=Luma(surface);return(Math.Max(first,second)+.05)/(Math.Min(first,second)+.05);
    }
    private static void SaveOwnerSurfaceVisual(FrameworkElement visual,string path)
    {
        var dpi=VisualTreeHelper.GetDpi(visual);
        var bitmap=new RenderTargetBitmap(Math.Max(1,(int)Math.Ceiling(visual.ActualWidth*dpi.DpiScaleX)),Math.Max(1,(int)Math.Ceiling(visual.ActualHeight*dpi.DpiScaleY)),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        bitmap.Render(visual);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(path);encoder.Save(file);
    }
    private sealed class OwnerSurfaceClock:TimeProvider {internal DateTimeOffset Now;public override DateTimeOffset GetUtcNow()=>Now;}
    private sealed class OwnerSurfaceHeldBackend:Upracadabra.Core.AppUpdates.IAppUpdateBackend
    {
        public readonly TaskCompletionSource FirstSeen=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource SecondSeen=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseFirst=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource ReleaseSecond=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Prepared {get;private set;}
        public int Applies {get;private set;}
        public async Task<Upracadabra.Core.AppUpdates.AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<Upracadabra.Core.AppUpdates.UpdateAgreement>? terms,CancellationToken ct)
        {
            Prepared++;var first=Prepared==1;(first?FirstSeen:SecondSeen).SetResult();
            await (first?ReleaseFirst:ReleaseSecond).Task.WaitAsync(ct);
            return new(row,row.Installed.Publisher,[],[],false,DateTimeOffset.UtcNow);
        }
        public Task<Upracadabra.Core.AppUpdates.AppUpdateResult> ApplyAsync(Upracadabra.Core.AppUpdates.AppUpdateReview review,IProgress<Upracadabra.Core.AppUpdates.AppUpdateProgress> progress,CancellationToken ct)
        {Applies++;throw new InvalidOperationException("This isolated held-preparation fixture must never receive Apply.");}
    }
    private sealed class OwnerSurfaceHeldApplyBackend:Upracadabra.Core.AppUpdates.IAppUpdateBackend
    {
        internal readonly TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Applies;
        public Task<Upracadabra.Core.AppUpdates.AppUpdateReview> PrepareAsync(Upracadabra.Core.Catalog.AppRow row,IReadOnlyList<Upracadabra.Core.AppUpdates.UpdateAgreement>? terms,CancellationToken ct)
            =>Task.FromResult(new Upracadabra.Core.AppUpdates.AppUpdateReview(row,row.Installed.Publisher,[],[],false,DateTimeOffset.UtcNow));
        public async Task<Upracadabra.Core.AppUpdates.AppUpdateResult> ApplyAsync(Upracadabra.Core.AppUpdates.AppUpdateReview review,IProgress<Upracadabra.Core.AppUpdates.AppUpdateProgress> progress,CancellationToken ct)
        {Applies++;progress.Report(new(Upracadabra.Core.AppUpdates.AppUpdatePhase.Installing,72));Started.SetResult();await Release.Task;return new(true,"Synthetic fixture result","Ok");}
    }
    private sealed class OwnerSurfaceTermsBackend:Upracadabra.Core.AppUpdates.IAppUpdateBackend
    {
        public int Applies {get;private set;}
        public Task<Upracadabra.Core.AppUpdates.AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<Upracadabra.Core.AppUpdates.UpdateAgreement>? terms,CancellationToken ct)
            =>Task.FromResult(new Upracadabra.Core.AppUpdates.AppUpdateReview(row,row.Installed.Publisher,[],[new("Synthetic terms","Review these fixture terms explicitly.","https://example.test/terms")],false,DateTimeOffset.UtcNow));
        public Task<Upracadabra.Core.AppUpdates.AppUpdateResult> ApplyAsync(Upracadabra.Core.AppUpdates.AppUpdateReview review,IProgress<Upracadabra.Core.AppUpdates.AppUpdateProgress> progress,CancellationToken ct)
        {Applies++;throw new InvalidOperationException("This package-terms fixture must never receive Apply.");}
    }
}
