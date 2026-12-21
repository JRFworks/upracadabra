using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Upracadabra.App;
public partial class MainWindow
{
    private TaskCompletionSource<bool>? modalCompletion;
    private ModalContent? currentModal;
    private AboutContent? hostedAbout;
    private IInputElement? modalInvoker;
    private int updateModalSessionDepth;
    private IDisposable BeginUpdateModalSession(){updateModalSessionDepth++;return new UpdateModalLease(this);}
    private sealed class UpdateModalLease(MainWindow owner):IDisposable
    {private bool disposed;public void Dispose(){if(disposed)return;disposed=true;if(--owner.updateModalSessionDepth==0&&!owner.ModalActive){owner.EndUpdateProgress();owner.AppUpdateBanner.Visibility=Visibility.Collapsed;owner.AppUpdateMessage.Text="";owner.BatchResultsButton.Visibility=Visibility.Collapsed;owner.UpdateRefreshPresentation();}}}
    private bool ModalActive=>modalCompletion is not null;
    private void UpdateModalBounds()
    {
        if(ModalLayer.ActualHeight<=0)return;
        var margin=ModalCard.Margin;
        ModalCard.MaxHeight=Math.Max(120,ModalLayer.ActualHeight-margin.Top-margin.Bottom);
        ModalCard.MaxWidth=Math.Max(240,ModalLayer.ActualWidth-margin.Left-margin.Right);
    }
    private async Task<bool> ShowModalAsync(ModalContent content,CancellationToken cancellationToken=default)
    {
        while(ModalActive||refreshContent is not null){await modalHostChanged.Task.WaitAsync(cancellationToken);if(headerClosing)return false;}
        if(headerClosing)return false;
        activeUpdateProgress?.SetMotion(false);
        if(updateModalSessionDepth>0){content.PreferredWidth=520;if(double.IsNaN(content.PreferredHeight))content.PreferredHeight=320;}
        modalInvoker=Keyboard.FocusedElement;currentModal=content;
        var previousMargin=ModalCard.Margin;
        var previousPadding=ModalCard.Padding;
        if(content.IsUpdatePanel)
        {
            // Give the review list room at the minimum supported window height.
            ModalCard.Margin=new Thickness(24,12,24,12);
            ModalCard.Padding=new Thickness(26,20,26,20);
            UpdateModalBounds();
        }
        var completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);modalCompletion=completion;
        content.DismissRequested+=CompleteModal;
        ParentSurface.IsEnabled=false;ModalPresenter.Content=content;ModalLayer.Visibility=Visibility.Visible;
        _=Dispatcher.BeginInvoke(()=>{if(ReferenceEquals(currentModal,content))content.CancelButton.Focus();},System.Windows.Threading.DispatcherPriority.Input);
        using var registration=cancellationToken.Register(()=>Dispatcher.BeginInvoke(()=>{if(ReferenceEquals(currentModal,content))CompleteModal(false);}));
        try{return await completion.Task;}
        finally
        {
            content.DismissRequested-=CompleteModal;hostedAbout?.Dismiss();hostedAbout=null;
            currentModal=null;modalCompletion=null;
            if(content.IsUpdatePanel){ModalCard.Margin=previousMargin;ModalCard.Padding=previousPadding;UpdateModalBounds();}
            if(updateModalSessionDepth>0){content.IsEnabled=false;}
            else if(ReferenceEquals(ModalPresenter.Content,content)){ModalPresenter.Content=null;ModalLayer.Visibility=Visibility.Collapsed;ParentSurface.IsEnabled=true;}
            if(activeUpdateProgress is { Hidden:false })PresentUpdateProgress();
            SignalModalHost();UpdateRefreshPresentation();
            var invoker=modalInvoker;modalInvoker=null;
            if(refreshContent is not null||headerClosing)invoker=null;
            if(activeUpdateProgress is { Hidden:false })activeUpdateProgress.HideButton.Focus();
            else if(invoker is UIElement {IsVisible:true,IsEnabled:true,Focusable:true} element)element.Focus();else if(refreshContent is null&&!headerClosing)UpdatesToggle.Focus();
        }
    }
    private void CompleteModal(bool accepted){if(accepted&&currentModal?.ConfirmButton.IsEnabled!=true)return;modalCompletion?.TrySetResult(accepted);}
    private async Task<bool> ShowPreparedReviewAsync(ModalContent content,Func<CancellationToken,Task> continueSources,CancellationToken ct)
    {
        using var continuation=CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task? preparing=null;
        async Task Prepare()
        {
            try{await continueSources(continuation.Token);}
            catch(Exception){if(ReferenceEquals(currentModal,content))content.BlockPreparation();}
        }
        void Continue(){if(preparing is null)preparing=Prepare();}
        content.SourceAcceptanceRequested+=Continue;
        try{return await ShowModalAsync(content,ct);}
        finally{content.SourceAcceptanceRequested-=Continue;continuation.Cancel();if(preparing is not null)await preparing;}
    }
    private async Task<bool> ShowAboutAsync()
    {
        if(ModalActive||viewModel.RefreshOperationActive||updateModalSessionDepth>0||viewModel.IsUpdatingApp){if(viewModel.IsUpdatingApp)CancelAppUpdateButton.Focus();else currentModal?.CancelButton.Focus();return false;}
        string? legalDocument;
        do
        {
            legalDocument=null;
            var content=new ModalContent("About Upracadabra!",confirmation:false,showHeading:false){PreferredWidth=480,PreferredHeight=360};
            var requested = false;
            hostedAbout = new(ownUpdates, OpenUri, () => viewModel.OwnUpdateRow is not null);
            content.Body.Children.Add(hostedAbout);
            hostedAbout.MoveActionsTo(content);
            hostedAbout.InstallRequested += () => { requested = true; CompleteModal(false); };
            hostedAbout.PrivacyRequested += () => { legalDocument = "Privacy"; CompleteModal(false); };
            hostedAbout.ThirdPartyNoticesRequested+=()=>{legalDocument="Third-party notices";CompleteModal(false);};
            hostedAbout.LicenseRequested+=()=>{legalDocument="License";CompleteModal(false);};
            await ShowModalAsync(content);
            if (requested && !headerClosing)
            {
                if (viewModel.OwnUpdateRow is { } row) await RunOwnInstallAsync(row);
                else await ShowErrorAsync("Select Check now to verify this update again.");
            }
            if (legalDocument == "Privacy" && !headerClosing)
                await ShowModalAsync(ModalContent.Privacy(OpenUri));
            else if (legalDocument is not null && !headerClosing)
            {
                var legal=new ModalContent(legalDocument,confirmation:false){PreferredWidth=600,PreferredHeight=520};
                var text=new TextBox{Text=legalDocument=="License"?Upracadabra.Core.BundledLegalDocuments.License:BundledThirdPartyNotices.Text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                    HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Height=350,FontSize=12,Padding=new(8)};
                text.SetResourceReference(Control.BackgroundProperty,"Surface");text.SetResourceReference(Control.ForegroundProperty,"Ink");
                System.Windows.Automation.AutomationProperties.SetName(text,legalDocument=="License"?"Upracadabra MIT license text":"Bundled third-party license and notice text");legal.Body.Children.Add(text);
                await ShowModalAsync(legal);
            }
        }while(legalDocument is not null&&!headerClosing);
        return false;
    }
    private async Task ShowErrorAsync(string message,string? details=null)
    {
        if(ModalActive){var previous=modalCompletion!.Task;CompleteModal(false);await previous;await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);}
        if(!headerClosing&&!ModalActive)await ShowModalAsync(ModalContent.Error(message,details));
    }
    private bool HandleModalKey(KeyEventArgs e)
    {
        if(!ModalActive)
        {
            if(activeUpdateProgress is {Hidden:false})
            {
                if(e.Key==Key.Escape){e.Handled=true;HideUpdateProgress();}
                else if(e.Key is Key.F5 or Key.F||e.SystemKey==Key.A)e.Handled=true;
                return true;
            }
            if(activeUpdateProgress is {Hidden:true}&&e.Key==Key.Escape){e.Handled=true;return true;}
            if(viewModel.IsUpdatingApp&&e.Key==Key.Escape){e.Handled=true;if(CancelAppUpdateButton.IsEnabled)OnCancelAppUpdate(this,new());return true;}
            if(updateModalSessionDepth==0)return false;
            if(e.Key==Key.Escape){e.Handled=true;if(activeUpdateProgress?.Stop.IsEnabled==true)activeUpdateProgress.Stop.RaiseEvent(new(Button.ClickEvent));else if(viewModel.IsRefreshing)viewModel.CancelRefresh();}
            else if(e.Key==Key.Enter&&Keyboard.FocusedElement is Button {IsEnabled:true} progressButton){e.Handled=true;progressButton.RaiseEvent(new(Button.ClickEvent));}
            else if(e.Key is Key.F5 or Key.F or Key.Tab || e.SystemKey==Key.A)e.Handled=true;
            return true;
        }
        if(e.Key==Key.Escape){e.Handled=true;CompleteModal(false);}
        else if(e.Key==Key.Enter&&Keyboard.FocusedElement is Button {IsEnabled:true} button){e.Handled=true;button.RaiseEvent(new(Button.ClickEvent));}
        else if(e.Key==Key.Tab){e.Handled=true;if(Keyboard.FocusedElement is UIElement focused)focused.MoveFocus(new TraversalRequest(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?FocusNavigationDirection.Previous:FocusNavigationDirection.Next));else currentModal!.CancelButton.Focus();}
        else if(e.Key is Key.F5 or Key.F || e.SystemKey==Key.A){e.Handled=true;}
        return true;
    }
}
