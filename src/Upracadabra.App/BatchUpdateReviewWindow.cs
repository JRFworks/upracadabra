using System.Windows;
using Upracadabra.Core.AppUpdates;
namespace Upracadabra.App;
internal sealed class BatchUpdateReviewWindow : Window
{
    internal readonly ModalContent ReviewContent;
    internal BatchUpdateReviewWindow(BatchUpdatePreparation review)
    {
        Title="Upracadabra! - review updates";Width=610;Height=570;MinWidth=480;MinHeight=420;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
        Style=(Style)Application.Current.FindResource(typeof(Window));NativeWindowIdentity.Attach(this,preview:!((App)Application.Current).HasExclusiveInstance);
        ReviewContent=ModalContent.Batch(review);Content=ReviewContent;
        ReviewContent.DismissRequested+=accepted=>{if(!accepted||ReviewContent.ConfirmButton.IsEnabled)DialogResult=accepted;};
        Loaded+=(_,_)=>ReviewContent.CancelButton.Focus();
    }
}
