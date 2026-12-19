using System.IO;
using System.Text.Json;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Platform.Windows;
using Upracadabra.Platform.Windows.AppUpdates;
namespace Upracadabra.App;
internal static class ReadOnlyPreparationDiagnostic
{
    internal static async Task RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        object report;
        try
        {
            var inventory=await App.CreateInventoryReader().ReadAsync(CancellationToken.None);
            // Bounded local smoke target identified in the owner-authorized inventory.
            // Its name only selects a read-only candidate; all update identity gates still apply.
            var app=inventory.Apps.Single(x=>x.Name.StartsWith("IrfanView",StringComparison.OrdinalIgnoreCase));
            var result=await new CatalogResolver(new WinGetClient()).ResolveAsync(app,CancellationToken.None);
            var row=AppStatusEvaluator.Evaluate(app,result,DateTimeOffset.UtcNow);
            var review=await new AppUpdateCoordinator(new WinGetAppUpdateBackend()).PrepareAsync(row,null,CancellationToken.None);
            report=new{Passed=true,ReadOnlyNativePreparation=true,review.SourceConsentRequired,PackageId=row.Catalog.Latest?.PackageId,
                InstalledVersion=app.InstalledVersion,AvailableVersion=row.Catalog.Latest?.Version,review.Publisher,review.InstallerSignature,
                SourceAgreementCount=review.SourceAgreements.Count,PackageAgreementCount=review.PackageAgreements.Count,
                SourceAgreementAcceptance=false,UpgradeCalls=0,InstallerDownloads=0,ExternalApplicationsChanged=false};
        }
        catch(Exception error){report=new{Passed=false,ReadOnlyNativePreparation=true,Error=error.ToString(),UpgradeCalls=0,InstallerDownloads=0,ExternalApplicationsChanged=false};}
        File.WriteAllText(Path.Combine(directory,"native-read-only-preparation.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
    }
}
