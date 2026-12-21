using System.Windows;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
namespace Upracadabra.App;
public partial class MainWindow
{
    private static CompatibilityDecision? CompatibilityFor(BatchItemOutcome item,DateTimeOffset now)
    {
        var target=item.Row.Catalog.Latest;if(target is null)return null;
        var goal=new UpdateProductGoal($"{target.SourceId}:{target.PackageId}",target.Version,target.Channel,ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage};
        return new CompatibilityDecisionPolicy().Assess(item.Row,goal,item.PreparationFailure??item.NativeResult?.PreparationFailure,[],now);
    }
    private async Task ShowResultsAsync(BatchUpdateResult result,Action<Uri>? open=null,TimeProvider? timeProvider=null)
    {
        // A result can request a new scan, never another installer.
        var results=ModalContent.Results(result,open??OpenUri,timeProvider:timeProvider,
            pending:item=>viewModel.IsCompletionPending(item.Row),approvedKeys:approvedBatchKeys,confirmedAfterCheck:viewModel.ConfirmedAfterCheck);
        var scan = await ShowModalAsync(results);
        if (result.Items is [var item] && MainWindowViewModel.RegistrationRejected(item)
            && ReferenceEquals(result, lastBatchResult))
        {
            // No installer ran. Don't replay this preflight warning over a fresh scan.
            lastBatchResult = null;
            AppUpdateBanner.Visibility = Visibility.Collapsed;
        }
        if (scan && results.ConfirmButton.Visibility == Visibility.Visible && !headerClosing
            && !IsHarness && !presentationOnly && !viewModel.RefreshOperationActive && viewModel.AreUpdateActionsEnabled)
            await viewModel.RefreshAsync();
    }

    private CompatibilityDecision? CurrentCompatibility(BatchItemOutcome item)
    {
        var decision=CompatibilityFor(item,DateTimeOffset.UtcNow);
        return decision is not null&&viewModel.TryResolveCompatibilityRow(decision,out _)?decision:null;
    }
    private async Task ShowCompatibilityAsync(AppRow row,CompatibilityDecision decision,Action<Uri>? open=null)
    {
        if(!decision.Binds(row,decision.Goal,DateTimeOffset.UtcNow)||!viewModel.TryResolveCompatibilityRow(decision,out _))
        {await ShowErrorAsync("Check this app again to review current compatibility information.");return;}
        void OpenCurrent(Uri page)
        {
            if(!viewModel.TryResolveCompatibilityRow(decision,out var current)||!OfficialPagePolicy.IsPageUri(page))return;
            var official=new BatchItemOutcome(current!,BatchItemDisposition.NeedsReview,"").GetOfficialPage(DateTimeOffset.UtcNow);
            if(page==decision.OfficialPage&&page==official||decision.HumanImpacts.Any(notice=>notice.SourceUri==page))
                (open??OpenUri)(page);
        }
        var content=ModalContent.Compatibility(decision,OpenCurrent);
        if(await ShowModalAsync(content)&&decision.OfficialPage is { } page)OpenCurrent(page);
    }
    // Preparation stays inline. Only an approved installation owns a progress panel.
    private UpdateProgressContent? activeUpdateProgress;
    private AppUpdateProgress inlineUpdateProgress=new(AppUpdatePhase.Preparing);
    private void ShowUpdateProgress(int position,int total,string name,AppUpdateProgress progress)
    {
        inlineMessageTimer.Stop();inlineUpdateProgress=progress;AppUpdateBanner.Visibility=Visibility.Visible;BatchResultsButton.Visibility=Visibility.Collapsed;
        CancelAppUpdateButton.Content="Cancel";CancelAppUpdateButton.Visibility=Visibility.Visible;CancelAppUpdateButton.IsEnabled=appUpdateCancellation?.IsCancellationRequested!=true&&(batchUpdateActive||progress.CanCancel);
        var phase=UpdateProgressContent.PhaseLabel(progress);
        var visiblePercent = UpdateProgressContent.VisiblePercent(progress);
        AppUpdateMessage.Text=(total>1?$"{position}/{total} · ":"")+name+": "+phase+(visiblePercent is { } percent?$" {percent:0}%":"");
        if(appUpdateCancellation?.IsCancellationRequested==true)AppUpdateMessage.Text=batchUpdateActive&&!progress.CanCancel?"Cancelling after current installation completes...":"Cancelling...";
        AppUpdateProgressBar.Visibility=Visibility.Visible;SetInlineProgress(visiblePercent);
    }
    private void PresentInlineResult(BatchUpdateResult result)
    {
        if(viewModel.RefreshOperationActive||activeUpdateProgress is not null){lastBatchResult=result;return;}
        AppUpdateProgressBar.Visibility=Visibility.Collapsed;CancelAppUpdateButton.Visibility=Visibility.Collapsed;
        AppUpdateBanner.Visibility=Visibility.Visible;
        bool ConfirmedLater(BatchItemOutcome item) => viewModel.ConfirmedAfterCheck(item) is not null;
        bool NeedsChecking(BatchItemOutcome item)=>!ConfirmedLater(item) && (viewModel.IsCompletionPending(item.Row)||item.NativeResult?.ReconciliationRequired==true
            ||item.Disposition is not (BatchItemDisposition.Updated or BatchItemDisposition.Cancelled)
            ||item.Disposition==BatchItemDisposition.Cancelled&&item.NativeResult?.CompletionEvidence!=UpdateCompletionEvidence.NoMutation);
        var cancelled=result.Items.Count>0&&result.Items.All(x=>x.Disposition==BatchItemDisposition.Cancelled&&!NeedsChecking(x));
        var attention=result.Items.Any(x=>NeedsChecking(x) || x.NativeResult?.RestartReported==true);
        if(cancelled)AppUpdateMessage.Text=result.Items.Count==1?result.Items[0].Row.Installed.Name+": Update canceled.":"Updates canceled.";
        else if (result.Items.Count == 1)
        {
            var item = result.Items[0];
            var summary = ConfirmedLater(item) ? "Installed version confirmed." : ModalContent.PythonSetupGuidance(item) ?? item.Disposition switch
            {
                BatchItemDisposition.Updated when item.NativeResult?.RestartReported == true => "Updated. Restart Windows to finish.",
                BatchItemDisposition.Updated => NeedsChecking(item) ? "Update finished. Check the installed version." : "Update complete!",
                BatchItemDisposition.PendingRegistration => "Waiting for App Installer registration. Checking automatically.",
                BatchItemDisposition.PendingActivation => "Not active yet. Close the app and use Check now.",
                BatchItemDisposition.RestartRequired => "Restart Windows, then use Check now.",
                BatchItemDisposition.FinishedUnverified => "Update not verified. Open Results.",
                BatchItemDisposition.Uncertain => "Update may still be running.",
                BatchItemDisposition.Cancelled => item.NativeResult?.CompletionEvidence == UpdateCompletionEvidence.NoMutation
                    ? "Update canceled." : "Installation ended. Check this app.",
                BatchItemDisposition.Failed when item.NativeResult?.Status == "VerificationFailed" => "Update not verified. Open Results.",
                BatchItemDisposition.Failed => "Update failed. Open Results.",
                BatchItemDisposition.Blocked when MainWindowViewModel.RegistrationRejected(item) => "Check the installed version with Check now.",
                _ => "Could not start. Open Results."
            };
            AppUpdateMessage.Text = item.Row.Installed.Name + ": " + summary;
        }
        else
        {
            var parts=new List<string>();
            var included=result.Items.Where(item=>approvedBatchKeys is null||
                approvedBatchKeys.Contains(Core.Inventory.InstalledInstanceKey.For(item.Row.Installed))).ToArray();
            var updated=included.Count(x=>ConfirmedLater(x)||x.Disposition==BatchItemDisposition.Updated&&!NeedsChecking(x));
            if(updated>0)parts.Add($"{updated} updated");
            var stopped=included.Count(x=>x.Disposition==BatchItemDisposition.Cancelled&&!NeedsChecking(x));
            if(stopped>0)parts.Add($"{stopped} canceled");
            var waiting=included.Count(x=>!ConfirmedLater(x) && x.Disposition is
                BatchItemDisposition.PendingRegistration or BatchItemDisposition.PendingActivation);
            var restart=included.Count(x=>!ConfirmedLater(x) && x.Disposition==BatchItemDisposition.RestartRequired);
            if(waiting>0)parts.Add($"{waiting} waiting for Windows");
            if(restart>0 || included.Any(x=>x.Disposition==BatchItemDisposition.Updated && x.NativeResult?.RestartReported==true))
                parts.Add("restart required");
            var other=included.Length-updated-stopped-waiting-restart;
            if(other>0)parts.Add(other==1?"1 needs checking":$"{other} need checking");
            var skipped=result.Items.Count-included.Length;
            if(skipped>0)parts.Add($"{skipped} skipped");
            AppUpdateMessage.Text=string.Join("  \u00b7  ",parts);
        }
        BatchResultsButton.Content="Results";BatchResultsButton.Visibility=attention||retainResults?Visibility.Visible:Visibility.Collapsed;
        inlineMessageTimer.Stop();if(!attention&&!retainResults)ExpireInlineMessage();
    }
    private readonly System.Windows.Threading.DispatcherTimer inlineMessageTimer=new(){Interval=TimeSpan.FromSeconds(5)};
    private EventHandler? inlineMessageExpired;
    private void ExpireInlineMessage()
    {
        inlineMessageTimer.Stop();if(inlineMessageExpired is not null)inlineMessageTimer.Tick-=inlineMessageExpired;var shown=AppUpdateMessage.Text;
        EventHandler? expire=null;expire=(_,_)=>{inlineMessageTimer.Stop();inlineMessageTimer.Tick-=expire;if(!viewModel.IsUpdatingApp&&!ownUpdates.BlocksOtherUpdates&&AppUpdateMessage.Text==shown){AppUpdateBanner.Visibility=Visibility.Collapsed;AppUpdateMessage.Text="";}};
        inlineMessageExpired=expire;inlineMessageTimer.Tick+=expire;inlineMessageTimer.Start();
    }

}
