using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;

namespace Upracadabra.App;

public partial class MainWindow
{
    private readonly OwnUpdateController ownUpdates;
    private readonly System.Windows.Threading.DispatcherTimer ownCheckTimer=new(){Interval=TimeSpan.FromHours(24)};
    private bool firstFrameReady;
    private bool ownShutdownQueued,ownInlineOperation,ownCancelRequested;
    private OwnUpdateController CreateOwnUpdates()
    {
        var version=typeof(App).Assembly.GetName().Version!.ToString(3);
        var policy=new SelfUpdatePolicy(App.PackageId,App.Channel,"x64",version,OwnReleaseSources.PublicRepository);
        return new(new(OwnInstallerBackendFactory.Create(policy),policy,()=>((App)Application.Current).HasExclusiveInstance && !((App)Application.Current).HasThirdPartyUpdateInProgress),
            automaticChecksEnabled: () => !IsHarness && !presentationOnly && !Core.AppUpdates.UpdateDistribution.IsStore
                && !App.IsPreview && viewModel.Options.AtStartup);
    }
    private void InitializeOwnUpdatePrompt()
    {
        ownUpdates.PropertyChanged+=OnOwnUpdateChanged;
        ContentRendered+=OnFirstContentRendered;
        ownCheckTimer.Tick+=async(_,_)=>{if(IsVisible && WindowState!=WindowState.Minimized)await ownUpdates.CheckAsync(automatic:true);};
        Activated+=async(_,_)=>{if(firstFrameReady && !IsHarness)await ownUpdates.CheckAsync(automatic:true);};
        UpdateOwnPrompt();
    }
    private async void OnFirstContentRendered(object? sender,EventArgs e)
    {
        if(firstFrameReady)return;firstFrameReady=true;
        if(IsHarness)return;
        ownCheckTimer.Start();await ownUpdates.CheckAsync(automatic:true);
    }
    private void OnOwnUpdateChanged(object? sender,PropertyChangedEventArgs e)
    {
        UpdateOwnPrompt();
        if(e.PropertyName==nameof(OwnUpdateController.BlocksOtherUpdates))UpdateSummary();
        if(ownUpdates.InstallerHandoffStarted && !ownShutdownQueued && !IsHarness && !presentationOnly){ownShutdownQueued=true;Dispatcher.BeginInvoke(()=>Application.Current.Shutdown());}
        if(e.PropertyName==nameof(OwnUpdateController.Message))UIElementAutomationPeer.CreatePeerForElement(OwnUpdateText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }
    private void UpdateOwnPrompt()
    {
        if(viewModel.RefreshOperationActive)return;
        OwnUpdateBanner.Visibility=ownUpdates.OfferVisible ? Visibility.Visible:Visibility.Collapsed;
        OwnUpdateText.Text=ownUpdates.Offer is { } next ? $"Upracadabra {next.Version} is available." : "";
        OwnUpdateInstall.IsEnabled=!ownUpdates.IsBusy && !viewModel.IsUpdatingApp; OwnUpdateInstall.Visibility=ownUpdates.OfferVisible ? Visibility.Visible:Visibility.Collapsed;
        OwnUpdateRetry.IsEnabled=!ownUpdates.BlocksOtherUpdates;OwnUpdateRetry.Visibility=false ? Visibility.Visible:Visibility.Collapsed;
        OwnUpdateLater.Visibility=ownUpdates.OfferVisible ? Visibility.Visible:Visibility.Collapsed;OwnUpdateReview.Visibility=OwnUpdateLater.Visibility;
        if(ownInlineOperation)
        {
            AppUpdateBanner.Visibility=Visibility.Visible;BatchResultsButton.Visibility=Visibility.Collapsed;
            AppUpdateMessage.Text=ownCancelRequested&&ownUpdates.BlocksOtherUpdates?"Cancelling...":ownUpdates.Message;
            AppUpdateProgressBar.Visibility=ownUpdates.BlocksOtherUpdates?Visibility.Visible:Visibility.Collapsed;
            SetInlineProgress(ownUpdates.Progress==0 ? null : ownUpdates.Progress);
            CancelAppUpdateButton.Content="Cancel";CancelAppUpdateButton.Visibility=ownUpdates.BlocksOtherUpdates?Visibility.Visible:Visibility.Collapsed;CancelAppUpdateButton.IsEnabled=!ownCancelRequested;
        }
    }
    private async void OnOwnInstall(object sender,RoutedEventArgs e)=>await RunOwnInstallAsync();
    private async Task RunOwnInstallAsync()
    {
        if(viewModel.RefreshOperationActive||viewModel.IsRefreshing||viewModel.HasUpdateCommand||viewModel.IsUpdatingApp||ownUpdates.IsBusy||ownUpdates.Offer is null)return;
        inlineMessageTimer.Stop();ownInlineOperation=true;ownCancelRequested=false;if(ModalActive)CompleteModal(false);
        try{await ownUpdates.InstallAsync();}
        finally{UpdateOwnPrompt();ownInlineOperation=false;if(ownUpdates.Message.Contains("cancel",StringComparison.OrdinalIgnoreCase))ExpireInlineMessage();}
    }
    private async void OnOwnRetry(object sender,RoutedEventArgs e)=>await ownUpdates.CheckAsync();
    private void OnOwnLater(object sender,RoutedEventArgs e)=>ownUpdates.Later();
    private void OnAllApps(object sender,RoutedEventArgs e)=>viewModel.UpdatesOnly=false;
    private void CloseOwnUpdates(){ownCheckTimer.Stop();ownUpdates.PropertyChanged-=OnOwnUpdateChanged;ownUpdates.Dispose();}
}
