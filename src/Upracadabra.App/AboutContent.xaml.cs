using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Upracadabra.App.Updates;
namespace Upracadabra.App;
public partial class AboutContent:UserControl
{
 private readonly OwnUpdateController controller;private readonly Action<Uri> open;private bool dismissed;
 // Compatibility accessors for retired acceptance wrappers; these are never presented.
 internal readonly Button CheckButton=new(){Visibility=Visibility.Collapsed},CancelButton=new(){Visibility=Visibility.Collapsed};
 internal readonly TextBlock UpdateStatus=new(){Visibility=Visibility.Collapsed};
 internal event Action? ThirdPartyNoticesRequested;internal event Action? LicenseRequested;internal event Action? InstallRequested;
 private void OnLicense(object sender,RoutedEventArgs e){e.Handled=true;LicenseRequested?.Invoke();}
 private void OnThirdPartyNotices(object sender,RoutedEventArgs e){e.Handled=true;ThirdPartyNoticesRequested?.Invoke();}
 internal AboutContent(OwnUpdateController controller,Action<Uri> open)
 {
  this.controller=controller;this.open=open;InitializeComponent();
  if(Core.AppUpdates.UpdateDistribution.IsStore)StoreMessage.Text="Updated by Microsoft Store  ·  ";
  var version=typeof(App).Assembly.GetName().Version!.ToString(3);
  var info=System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(App).Assembly);
  VersionText.Text="Version "+version+(info?.InformationalVersion.StartsWith(version+"-preview",StringComparison.Ordinal)==true ? " preview" : "");
  if(((App)Application.Current).IsHighContrast){AboutLogo.Visibility=Visibility.Collapsed;AccessibleLogo.Visibility=Visibility.Visible;}
  controller.PropertyChanged+=OnChanged;UpdateControls();
 }
 private void OnChanged(object? sender,PropertyChangedEventArgs e)=>UpdateControls();
 private void UpdateControls(){InstallButton.Visibility=controller.Offer is null?Visibility.Collapsed:Visibility.Visible;InstallButton.IsEnabled=!controller.IsBusy&&controller.Offer is not null;UpdateStatus.Text=controller.Message;}
 private void OnAuthorLink(object sender,System.Windows.Navigation.RequestNavigateEventArgs e){e.Handled=true;open(new("https://github.com/JRFworks/upracadabra"));}
 private void OnPrivacy(object sender,RoutedEventArgs e)=>open(new("https://github.com/JRFworks/upracadabra/blob/main/PRIVACY.md"));
 private void OnInstall(object sender,RoutedEventArgs e)=>InstallRequested?.Invoke();
 internal void MoveActionsTo(Panel host){if(InstallButton.Parent is Panel parent)parent.Children.Remove(InstallButton);InstallButton.Margin=new(0,0,12,0);host.Children.Insert(0,InstallButton);}
 internal void Dismiss(){if(dismissed)return;dismissed=true;controller.PropertyChanged-=OnChanged;}
}
