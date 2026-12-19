using System.Windows;
using Upracadabra.Core.AppUpdates;
namespace Upracadabra.App;
internal sealed class AppUpdateReviewWindow : Window
{
    internal readonly ModalContent ReviewContent;
    internal System.Windows.Controls.Button ConfirmButton=>ReviewContent.ConfirmButton;
    internal System.Windows.Controls.CheckBox TermsAcceptance=>ReviewContent.Acceptances.Values.Single();
    internal AppUpdateReviewWindow(AppUpdateReview review)
    {
        Title="Upracadabra! - review updates";Width=610;Height=570;MinWidth=480;MinHeight=420;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
        Style=(Style)Application.Current.FindResource(typeof(Window));NativeWindowIdentity.Attach(this,preview:!((App)Application.Current).HasExclusiveInstance);
        ReviewContent=ModalContent.Update(review);ReviewContent.CancelButton.IsCancel=true;Content=ReviewContent;
        ReviewContent.DismissRequested+=accepted=>{if(!accepted||ReviewContent.ConfirmButton.IsEnabled)DialogResult=accepted;};
        Loaded+=(_,_)=>ReviewContent.CancelButton.Focus();
    }
}
