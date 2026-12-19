using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
namespace Upracadabra.App;
public partial class MainWindow
{
 private static IReadOnlyList<AppRow> MockupRows()
 {
  var definitions=new[]{("Microsoft.VisualStudioCode","Visual Studio Code","Microsoft Corporation","1.95.3","1.106.1","https://code.visualstudio.com"),
   ("RARLab.WinRAR","WinRAR","win.rar GmbH","7.01","7.13","https://www.win-rar.com"),
   ("Adobe.Acrobat.Reader.64-bit","Adobe Acrobat Reader","Adobe","24.005.20320","25.001.20997","https://www.adobe.com/acrobat/pdf-reader.html"),
   ("IrfanSkiljan.IrfanView","IrfanView","Irfan Skiljan","4.73","4.76","https://www.irfanview.com"),
   ("Telegram.TelegramDesktop","Telegram Desktop","Telegram FZ-LLC","5.10.1","6.2.1","https://desktop.telegram.org"),
   ("VideoLAN.VLC","VLC media player","VideoLAN","3.0.21","3.0.21","https://www.videolan.org/vlc/"),
   ("Fixture.Unknown","An unmatched application","Example publisher","Unknown","Unknown","https://example.test")};
  return definitions.Select((d,i)=>new AppRow(new(d.Item1,d.Item2,d.Item3,d.Item4,"x64","user","",["Illustrative native UI fixture"]){ProductCode=d.Item1,InstallerType="msi",CatalogPackageId=d.Item1},
   new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,d.Item1,d.Item5,"","x64","msi",null){Scope="user",IsApplicable=true},i==5?VersionRelation.Equal:VersionRelation.Greater,DateTimeOffset.UtcNow,"Illustrative fixture: these are not results from this PC."){ProductPage=new Uri(d.Item6)},
   i==6?AppStatus.UnknownVersion:i==5?AppStatus.NoNewerCatalogVersion:AppStatus.UpdateAvailable,false)).Select(row=>row.Status==AppStatus.UpdateAvailable?OwnerOutcomeFixtures.NativeAvailable(row):row).ToArray();
 }
 private sealed class MockupInventory:IInventoryReader
 {
  public int Calls;
  public async Task<InventorySnapshot> ReadAsync(CancellationToken token){Calls++;await Task.Delay(2000,token);return new(MockupRows().Select(x=>x.Installed).ToArray(),[],DateTimeOffset.UtcNow);}
 }
 private sealed class MockupCatalog:ICatalogResolver
 {public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken token)=>Task.FromResult(MockupRows().Single(x=>x.Installed.Identity==app.Identity).Catalog);}
 private static MockupInventory? validationInventory;
 internal static MainWindowViewModel CreateMockupValidationViewModel(){validationInventory=new();return new(new RefreshCoordinator(validationInventory,new MockupCatalog()));}
 private Task RunMockupSmokeAsync()=>RunOwnerCorrectionDiagnosticAsync();
}
