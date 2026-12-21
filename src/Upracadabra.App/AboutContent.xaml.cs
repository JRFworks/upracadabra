using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Upracadabra.App.Updates;
namespace Upracadabra.App;
public partial class AboutContent:UserControl
{
 private readonly OwnUpdateController controller;private readonly Action<Uri> open;
 private ModalContent? host;
 private readonly Func<bool>? canReview;private bool dismissed;
 // Compatibility accessors for retired acceptance wrappers; these are never presented.
 internal readonly Button CheckButton=new(){Visibility=Visibility.Collapsed},CancelButton=new(){Visibility=Visibility.Collapsed};
 internal readonly TextBlock UpdateStatus=new(){Visibility=Visibility.Collapsed};
 internal event Action? PrivacyRequested;
 internal event Action? ThirdPartyNoticesRequested;internal event Action? LicenseRequested;internal event Action? InstallRequested;
 private void OnLicense(object sender,RoutedEventArgs e){e.Handled=true;LicenseRequested?.Invoke();}
 private void OnThirdPartyNotices(object sender,RoutedEventArgs e){e.Handled=true;ThirdPartyNoticesRequested?.Invoke();}
 internal AboutContent(OwnUpdateController controller, Action<Uri> open, Func<bool>? canReview = null)
 {
  this.controller=controller;this.open=open;this.canReview=canReview;InitializeComponent();
  if(Core.AppUpdates.UpdateDistribution.IsStore)StoreMessage.Text="Updated by Microsoft Store  ·  ";
  var version=typeof(App).Assembly.GetName().Version!.ToString(3);
  VersionText.Text="Version "+version+(App.IsPreview ? " preview" : "");
  if(((App)Application.Current).IsHighContrast){AboutLogo.Visibility=Visibility.Collapsed;AccessibleLogo.Visibility=Visibility.Visible;}
  controller.PropertyChanged+=OnChanged;UpdateControls();
 }
 private void OnChanged(object? sender,PropertyChangedEventArgs e)=>UpdateControls();
 private void UpdateControls()
 {
  var available = controller.Offer is not null && (canReview?.Invoke() ?? true);
  host?.SetCloseOnly(!available);
  InstallButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
  InstallButton.IsEnabled = available && !controller.IsBusy;
  UpdateStatus.Text = controller.Message;
 }
 private void OnAuthorLink(object sender,System.Windows.Navigation.RequestNavigateEventArgs e){e.Handled=true;open(new("https://www.jrf.works/"));}
 private void OnPrivacy(object sender, RoutedEventArgs e) { e.Handled = true; PrivacyRequested?.Invoke(); }
 private void OnInstall(object sender,RoutedEventArgs e)=>InstallRequested?.Invoke();
 internal void MoveActionsTo(ModalContent modal)
 {
  if (InstallButton.Parent is Panel parent) parent.Children.Remove(InstallButton);
  host = modal;
  modal.Actions.Children.Add(InstallButton);
  UpdateControls();
 }
 internal void Dismiss(){if(dismissed)return;dismissed=true;controller.PropertyChanged-=OnChanged;}
}
