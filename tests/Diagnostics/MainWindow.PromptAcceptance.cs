using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;
namespace Upracadabra.App;
public partial class MainWindow
{
    private async Task RunOwnPromptPresentationAcceptanceAsync(string directory)
    {
        var current=Version.Parse(typeof(App).Assembly.GetName().Version!.ToString(3));
        var next=new Version(current.Major,current.Minor,current.Build+1).ToString(3);
        var backend=new PresentationOfferBackend(new(Guid.NewGuid(),App.PackageId,next,App.Channel,"x64",OwnReleaseSources.PublicRepository){ReleaseNotes="Illustrative update-prompt fixture. No external release is used."});
        var policy=new SelfUpdatePolicy(App.PackageId,App.Channel,"x64",current.ToString(3),OwnReleaseSources.PublicRepository);
        using var controller=new OwnUpdateController(new(backend,policy,()=>false));
        var preview=new MainWindow(viewModel,null,null,controller,presentationOnly:true){Owner=this,Title="Upracadabra! — illustrative own-update prompt"};
        var loadedBeforeCheck=false;
        preview.Loaded+=(_,_)=>loadedBeforeCheck=backend.Checks==0 && !preview.firstFrameReady;
        try
        {
            preview.Show();await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if(!loadedBeforeCheck || !preview.firstFrameReady || backend.Checks!=1 || !controller.IsBusy)throw new InvalidOperationException("Automatic own check did not wait for the first-render gate and start exactly once.");
            preview.OnFirstContentRendered(preview,EventArgs.Empty);
            var aboutTask=preview.ShowAboutAsync();var about=preview.hostedAbout!;
            if(about.CheckButton.IsEnabled || about.InstallButton.IsEnabled || about.CancelButton.Visibility!=Visibility.Visible)throw new InvalidOperationException("Shared About controls did not reflect the startup check in progress.");
            backend.Release();var deadline=DateTimeOffset.UtcNow+TimeSpan.FromSeconds(5);
            while(controller.IsBusy && DateTimeOffset.UtcNow<deadline)await Task.Delay(10);
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if(preview.OwnUpdateBanner.Visibility!=Visibility.Visible || !about.InstallButton.IsEnabled || !about.UpdateStatus.Text.Contains(next))throw new InvalidOperationException("Shared native prompt/About did not display the checked release.");
            preview.FooterText.Text="Illustrative own-update prompt fixture; no external release or installer used.";
            SaveWindowScreenshot(preview,Path.Combine(directory,"illustrative-own-update-prompt.png"));
            SaveWindowScreenshot(preview,Path.Combine(directory,"illustrative-shared-about-offer.png"));
            preview.OwnUpdateLater.RaiseEvent(new(Button.ClickEvent));
            if(preview.OwnUpdateBanner.Visibility!=Visibility.Collapsed || backend.Mutations!=0 || backend.Checks!=1)throw new InvalidOperationException("Later or repeated first-render event caused acquisition or duplicate checking.");
            preview.CompleteModal(false);await aboutTask;
            File.WriteAllText(Path.Combine(directory,"own-prompt-presentation.json"),JsonSerializer.Serialize(new{Passed=true,ActualInstalledProduct=false,ExternalReleaseUsed=false,FirstRenderGate=true,AutomaticCheckCount=backend.Checks,SharedBusyAndOfferState=true,MainPromptVisible=true,LaterDismissed=true,DownloadOrApplyCalls=backend.Mutations},new JsonSerializerOptions{WriteIndented=true}));
        }
        finally{preview.Close();}
    }
    private sealed class PresentationOfferBackend(SelfUpdateOffer offer):ISelfUpdateBackend
    {
        private readonly TaskCompletionSource<SelfUpdateOffer?> result=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Checks,Mutations;
        public Task<SelfUpdateOffer?> CheckAsync(CancellationToken ct){Checks++;return result.Task.WaitAsync(ct);}
        public void Release()=>result.TrySetResult(offer);
        public Task DownloadAndValidateAsync(SelfUpdateOffer offer,IProgress<int>? progress,CancellationToken ct){Mutations++;throw new InvalidOperationException("Presentation fixtures cannot acquire packages.");}
        public Task<InstallerHandoffResult> LaunchInstallerAsync(SelfUpdateOffer offer,CancellationToken ct){Mutations++;throw new InvalidOperationException("Presentation fixtures cannot apply packages.");}
    }
}
