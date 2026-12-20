using System.Windows;
using System.Windows.Input;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;

namespace Upracadabra.App;

public partial class MainWindow
{
    private bool retainResults;
    private bool MonitorMotion => CanAnimate && !ModalActive;

    private UpdateProgressContent StartUpdateProgress(AppRow row, int count)
    {
        var monitor = new UpdateProgressContent(StopCurrentStep, HideUpdateProgress);
        activeUpdateProgress = monitor;
        monitor.PromptHint = () => ShowPromptHint(monitor);
        ReportUpdateProgress(monitor, row, 1, count, new(AppUpdatePhase.Preparing));
        PresentUpdateProgress();
        return monitor;
    }

    private void ReportUpdateProgress(UpdateProgressContent monitor, AppRow row, int position, int total, AppUpdateProgress state)
    {
        if (headerClosing || !ReferenceEquals(activeUpdateProgress, monitor) || monitor.Checking || appUpdateCancellation is null) return;
        ShowUpdateProgress(position, total, RowPresentation.Title(row, DateTimeOffset.UtcNow), state);
        var canStop = state.CanCancel || position < total;
        CancelAppUpdateButton.Content = state.CanCancel ? "Cancel" : "Stop after this app";
        CancelAppUpdateButton.Visibility = monitor.Hidden && canStop ? Visibility.Visible : Visibility.Collapsed;
        monitor.Update(row, position, total, state, appUpdateCancellation.IsCancellationRequested, canStop, MonitorMotion);
        UpdateProgressBanner(monitor);
    }

    private void ShowPromptHint(UpdateProgressContent monitor)
    {
        if (!monitor.Hidden || !monitor.ShowingHint || monitor.Checking || !ReferenceEquals(monitor, activeUpdateProgress)
            || appUpdateCancellation?.IsCancellationRequested != false) return;
        const string hint = "Check the taskbar for an installer prompt";
        if (AppUpdateMessage.Text.StartsWith(hint, StringComparison.Ordinal)) return;
        AppUpdateMessage.Text = hint + " · " + AppUpdateMessage.Text;
        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(AppUpdateMessage)
            ?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private void UpdateProgressBanner(UpdateProgressContent monitor)
    {
        ShowPromptHint(monitor);
        AppUpdateBanner.Visibility = monitor.Hidden ? Visibility.Visible : Visibility.Collapsed;
        BatchResultsButton.Content = "Show progress";
        BatchResultsButton.Visibility = monitor.Hidden ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PresentUpdateProgress()
    {
        if (activeUpdateProgress is not { Hidden:false } monitor || headerClosing || ModalActive) return;
        ParentSurface.IsEnabled = false;
        ModalPresenter.Content = monitor;
        ModalLayer.Visibility = Visibility.Visible;
        monitor.SetMotion(MonitorMotion);
        UpdateProgressBanner(monitor);
        monitor.HideButton.Focus();
    }

    private void HideUpdateProgress()
    {
        if (activeUpdateProgress is not { } monitor || ModalActive) return;
        monitor.Hidden = true;
        monitor.SetMotion(false);
        DetachProgress(monitor);
        UpdateProgressBanner(monitor);
        CancelAppUpdateButton.Visibility = monitor.Stop.Visibility;
        BatchResultsButton.Focus();
    }

    private void StopCurrentStep()
    {
        if (activeUpdateProgress is not { } monitor || !monitor.Stop.IsEnabled || monitor.Stop.Visibility != Visibility.Visible) return;
        if (monitor.Checking)
        {
            viewModel.CancelRefresh();
            AppUpdateMessage.Text = "Stopping the check…";
        }
        else OnCancelAppUpdate(this, new RoutedEventArgs());
        monitor.Status.Text = AppUpdateMessage.Text;
        monitor.Stop.IsEnabled = CancelAppUpdateButton.IsEnabled = false;
    }

    private void DetachProgress(UpdateProgressContent monitor)
    {
        if (!ReferenceEquals(ModalPresenter.Content, monitor)) return;
        ModalPresenter.Content = null;
        ModalLayer.Visibility = Visibility.Collapsed;
        ParentSurface.IsEnabled = true;
        SignalModalHost();
    }

    private void EndUpdateProgress()
    {
        if (activeUpdateProgress is not { } monitor) return;
        activeUpdateProgress = null;
        monitor.Finish();
        DetachProgress(monitor);
    }

    private async Task FinishUpdateAsync(BatchUpdateResult result)
    {
        var monitor = activeUpdateProgress;
        lastBatchResult = result;
        try
        {
            await viewModel.RefreshAfterCompletedUpdatesAsync(result, () =>
            {
                if (monitor is null) return;
                monitor.CheckInstallations(MonitorMotion);
                AppUpdateMessage.Text = "Checking installed versions…";
                CancelAppUpdateButton.Content = "Stop checking";
                CancelAppUpdateButton.IsEnabled = true;
                CancelAppUpdateButton.Visibility = monitor.Hidden ? Visibility.Visible : Visibility.Collapsed;
            });
        }
        finally
        {
            retainResults = monitor?.Hidden == true;
            EndUpdateProgress();
        }
        if (headerClosing) return;
        PresentInlineResult(lastBatchResult);
        var rejected = monitor is null && lastBatchResult.Items is [var item] && MainWindowViewModel.RegistrationRejected(item);
        if ((monitor is { Hidden:false } || rejected) && !ModalActive && !viewModel.RefreshOperationActive)
        {
            AppUpdateBanner.Visibility = Visibility.Collapsed;
            await ShowResultsAsync(lastBatchResult);
        }
    }
}
