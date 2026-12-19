using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Upracadabra.App.Updates;
namespace Upracadabra.App;
// Compatibility wrapper for retired acceptance source only. Production uses the parent modal host.
public partial class AboutWindow : Window
{
 private readonly AboutContent about;
 public AboutWindow()=>throw new NotSupportedException("Standalone About is retired.");
 internal AboutWindow(InstalledUpdateAcceptance? acceptance)=>throw new NotSupportedException("Legacy Velopack acceptance is retired.");
 internal AboutWindow(OwnUpdateController controller){InitializeComponent();about=new(controller,_=>{});LegacyContent.Content=about;}
 internal Button InstallButton=>about.InstallButton;
 internal Button CheckButton=>about.CheckButton;
 internal Button CancelButton=>about.CancelButton;
 internal TextBlock UpdateStatus=>about.UpdateStatus;
 private void OnClosing(object? sender,CancelEventArgs e)=>about?.Dismiss();
}
