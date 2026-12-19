using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;

namespace Upracadabra.App;
public partial class MainWindow
{
    private async Task RunAppUpdatePresentationAcceptanceAsync(string directory)
    {
        var now=DateTimeOffset.UtcNow;
        var row=new AppRow(new("product:fixture:user","Example app","Example publisher","1.0","x64","user","",["Isolated presentation fixture"])
            {ProductCode="{01234567-89AB-CDEF-0123-456789ABCDEF}",InstallerType="msi",CatalogPackageId="Example.App"},
            new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,"Example.App","2.0","","x64","msi",null){Scope="user",IsApplicable=true},VersionRelation.Greater,now,"Illustrative; no external action"),AppStatus.UpdateAvailable,false);
        var backend=new AppUpdatePresentationBackend();var coordinator=new AppUpdateCoordinator(backend);
        var review=await coordinator.PrepareAsync(row,null,CancellationToken.None);
        var dialog=new AppUpdateReviewWindow(review){Owner=this};
        dialog.Loaded+=async(_,_)=>{
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if(dialog.ConfirmButton.IsEnabled || dialog.TermsAcceptance.IsChecked==true)throw new InvalidOperationException("Update consent was preselected.");
            SaveWindowScreenshot(dialog,Path.Combine(directory,"illustrative-app-update-review.png"));
            dialog.Width=480;dialog.Height=420;await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            SaveWindowScreenshot(dialog,Path.Combine(directory,"illustrative-app-update-review-minimum.png"));
            if(!dialog.TermsAcceptance.IsVisible || dialog.TermsAcceptance.ActualHeight<10)throw new InvalidOperationException("Consent footer is not visible at minimum size.");
            var cancelButton=FindCancel(dialog);
            cancelButton.Focus();cancelButton.MoveFocus(new(System.Windows.Input.FocusNavigationDirection.Previous));
            if(!ReferenceEquals(System.Windows.Input.Keyboard.FocusedElement,dialog.TermsAcceptance))throw new InvalidOperationException("Consent is not reachable by reverse Tab from safe Cancel.");
            dialog.TermsAcceptance.IsChecked=true;
            if(!dialog.ConfirmButton.IsEnabled)throw new InvalidOperationException("Explicit consent did not enable confirmation.");
            dialog.ConfirmButton.RaiseEvent(new(Button.ClickEvent));
        };
        if(dialog.ShowDialog()!=true)throw new InvalidOperationException("Native review did not confirm fixture.");
        var longReview=new AppUpdateReviewWindow(review with{PackageAgreements=[new("Long illustrative terms",string.Join(" ",Enumerable.Repeat("Illustrative agreement text remains scrollable and never hides the confirmation footer.",30)),"https://example.test/long-terms")]}){Owner=this,Width=480,Height=420};
        longReview.Loaded+=async(_,_)=>{await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);SaveWindowScreenshot(longReview,Path.Combine(directory,"illustrative-app-update-long-terms.png"));longReview.DialogResult=false;};
        longReview.ShowDialog();
        await coordinator.ConfirmAsync(review,review.Fingerprint,new Progress<AppUpdateProgress>(state=>{
            AppUpdateBanner.Visibility=Visibility.Visible; AppUpdateMessage.Text=$"Illustrative example: {state.Phase}";
            AppUpdateProgressBar.Visibility=Visibility.Visible;SetInlineProgress(state.Percent);
            CancelAppUpdateButton.Visibility=state.CanCancel?Visibility.Visible:Visibility.Collapsed;
        }),CancellationToken.None);
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        SaveWindowScreenshot(this,Path.Combine(directory,"illustrative-app-update-progress.png"));
        AppUpdateBanner.Visibility=Visibility.Collapsed;
        var allBefore=viewModel.AllApps;viewModel.UpdatesOnly=false;var originalRows=viewModel.VisibleApps.ToList();
        viewModel.SetSnapshot(new([row with{Installed=row.Installed with{Name="Illustrative eligible application with a long name",InstalledVersion="1.2026.10.12.0000000000000000000001"},Catalog=row.Catalog with{Latest=row.Catalog.Latest! with{Version="2.2026.10.12.0000000000000000000001"}}}],[],now,now,true));
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        FooterText.Text="Illustrative eligible row; no external installer or browser used.";
        SaveWindowScreenshot(this,Path.Combine(directory,"illustrative-eligible-long-versions.png"));
        viewModel.SetSnapshot(new(originalRows,[],now,now,true));viewModel.UpdatesOnly=!allBefore;
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        File.WriteAllText(Path.Combine(directory,"native-identity-readback.json"),JsonSerializer.Serialize(NativeWindowIdentity.Readback(this,preview:true),new JsonSerializerOptions{WriteIndented=true}));
        NativeFrameCapture.Save(this,Path.Combine(directory,"native-window-including-caption.png"));
        SaveWindowScreenshot(this,Path.Combine(directory,"render-125-percent.png"),1.25);
        WindowState=WindowState.Maximized;await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        SaveWindowScreenshot(this,Path.Combine(directory,"native-window-maximized.png"));WindowState=WindowState.Normal;
        File.WriteAllText(Path.Combine(directory,"app-update-presentation.json"),JsonSerializer.Serialize(new {Passed=true,ConsentInitiallyUnchecked=true,ExactDialogConfirmed=true,FakeApplyCalls=backend.Applies,RealWinGetMutationCalls=0,ExternalApplicationsChanged=false,NativeWindowIdentity.ProcessResult,NativeWindowIdentity.WindowResult,FourColumns=ApplicationsGrid.Columns.Count==4},new JsonSerializerOptions{WriteIndented=true}));
    }
    private static Button FindCancel(DependencyObject parent)
    {
        if(parent is Button {IsCancel:true} button)return button;
        for(var i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);i++){
            try{return FindCancel(System.Windows.Media.VisualTreeHelper.GetChild(parent,i));}catch(InvalidOperationException){}
        }
        throw new InvalidOperationException("Safe Cancel control missing.");
    }
    private sealed class AppUpdatePresentationBackend:IAppUpdateBackend
    {
        public int Applies;
        public Task<AppUpdateReview> PrepareAsync(AppRow row,IReadOnlyList<UpdateAgreement>? source,CancellationToken ct)
            =>Task.FromResult(new AppUpdateReview(row,"Example publisher",[],[new("Illustrative terms","These are presentation fixtures. No external application or installer is used.","https://example.test/terms")],false,DateTimeOffset.UtcNow));
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
        {Applies++;progress.Report(new(AppUpdatePhase.Downloading,54));progress.Report(new(AppUpdatePhase.Installing));return Task.FromResult(new AppUpdateResult(false,"Illustrative installer state","Fixture"));}
    }
}
