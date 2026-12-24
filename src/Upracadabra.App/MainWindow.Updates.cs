using System.ComponentModel;
using System.Windows;
using Upracadabra.Core.Catalog;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;

namespace Upracadabra.App;

public partial class MainWindow
{
    private readonly OwnUpdateController ownUpdates;
    private bool ownShutdownQueued,ownInlineOperation,ownCancelRequested;
    private OwnUpdateController CreateOwnUpdates()
    {
        var version=typeof(App).Assembly.GetName().Version!.ToString(3);
        var policy=new SelfUpdatePolicy(App.PackageId,App.Channel,"x64",version,OwnReleaseSources.PublicRepository);
        return new(new(OwnInstallerBackendFactory.Create(policy), policy,
            () => ((App)Application.Current).HasExclusiveInstance && !((App)Application.Current).HasThirdPartyUpdateInProgress));
    }
    private void InitializeOwnUpdatePrompt()
    {
        // The scanner owns the check. Opening About, activating a window and
        // restoring a saved list never start an independent network operation.
#if !STORE_PACKAGE
        if (!IsHarness && !presentationOnly)
            viewModel.OwnScanner = new(ownUpdates, AppContext.BaseDirectory, App.IsPreview);
#endif
        ownUpdates.PropertyChanged += OnOwnUpdateChanged;
    }
    private void OnOwnUpdateChanged(object? sender,PropertyChangedEventArgs e)
    {
        UpdateOwnPrompt();
        if(e.PropertyName==nameof(OwnUpdateController.BlocksOtherUpdates))UpdateSummary();
        if(ownUpdates.InstallerHandoffStarted && !ownShutdownQueued && !IsHarness && !presentationOnly){ownShutdownQueued=true;Dispatcher.BeginInvoke(()=>Application.Current.Shutdown());}
        if(ownInlineOperation && e.PropertyName==nameof(OwnUpdateController.Message))UIElementAutomationPeer.CreatePeerForElement(AppUpdateMessage)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
    private void UpdateOwnPrompt()
    {
        if(viewModel.RefreshOperationActive)return;
        if(ownInlineOperation)
        {
            AppUpdateBanner.Visibility=Visibility.Visible;BatchResultsButton.Visibility=Visibility.Collapsed;
            AppUpdateMessage.Text=ownCancelRequested&&ownUpdates.BlocksOtherUpdates?"Cancelling...":ownUpdates.Message;
            AppUpdateProgressBar.Visibility=ownUpdates.BlocksOtherUpdates?Visibility.Visible:Visibility.Collapsed;
            SetInlineProgress(ownUpdates.Progress==0 ? null : ownUpdates.Progress);
            CancelAppUpdateButton.Content="Cancel";CancelAppUpdateButton.Visibility=ownUpdates.BlocksOtherUpdates?Visibility.Visible:Visibility.Collapsed;CancelAppUpdateButton.IsEnabled=!ownCancelRequested;
        }
    }
    private async Task RunOwnInstallAsync(AppRow? row = null)
    {
        if (presentationOnly || headerClosing || ModalActive || row is null ||
            !viewModel.CanReviewOwnUpdate(row)) return;
        if (!viewModel.CanStartDirectly(row) && !await ShowModalAsync(ModalContent.OwnUpdate(row))) return;
        if (headerClosing) return;
        if (!viewModel.CanReviewOwnUpdate(row))
        {
            await ShowErrorAsync("The update changed. Select Check now to verify it again.");
            return;
        }
        await DownloadOwnInstallerAsync();
    }
    private async Task DownloadOwnInstallerAsync()
    {
        if(viewModel.RefreshOperationActive||viewModel.IsRefreshing||viewModel.HasUpdateCommand||viewModel.IsUpdatingApp||ownUpdates.IsBusy||ownUpdates.Offer is null)return;
        inlineMessageTimer.Stop();ownInlineOperation=true;ownCancelRequested=false;if(ModalActive)CompleteModal(false);
        try{await ownUpdates.InstallAsync();}
        finally{UpdateOwnPrompt();ownInlineOperation=false;if(ownUpdates.Message.Contains("cancel",StringComparison.OrdinalIgnoreCase))ExpireInlineMessage();}
    }
    private void OnAllApps(object sender,RoutedEventArgs e)=>viewModel.UpdatesOnly=false;
    private void CloseOwnUpdates(){ownUpdates.PropertyChanged-=OnOwnUpdateChanged;ownUpdates.Dispose();}
}
