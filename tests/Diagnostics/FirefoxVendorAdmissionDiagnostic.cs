using System.IO;
using System.Text.Json;
using Upracadabra.Platform.Windows;
using Upracadabra.Platform.Windows.AppUpdates;
namespace Upracadabra.App;
// Explicit read-only admission diagnostic. No provider metadata/download, Prepare/Apply or journal access.
internal static class FirefoxVendorAdmissionDiagnostic
{
    internal static async Task LegacyFingerprintAsync(string projection,string directory)
    {
        if(new FileInfo(projection).Length>131072)throw new InvalidDataException("Legacy projection exceeds budget.");
        using var document=JsonDocument.Parse(await File.ReadAllTextAsync(projection));
        var original=document.RootElement.GetProperty("OriginalJson").GetString()!;
        var expected=document.RootElement.GetProperty("ExpectedLegacyFingerprint").GetString()!;
        var app=JsonSerializer.Deserialize<Upracadabra.Core.Inventory.InstalledApp>(original)!;
        var actual=Upracadabra.Core.AppUpdates.UpdatePlanningRequest.Fingerprint(app);
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory,"legacy-fingerprint.json"),JsonSerializer.Serialize(new{Passed=actual==expected,Expected=expected,Actual=actual,OptionalProofAbsent=app.FirefoxInstallation is null,OwnerJournalAccess=false},new JsonSerializerOptions{WriteIndented=true}));
        if(actual!=expected)throw new InvalidOperationException("Legacy fingerprint changed.");
    }
    internal static async Task RunAsync(string directory)
    {
        var inventory=await new RegistryInventorySource().ReadAsync(default);
        var candidates=inventory.Apps.Where(FirefoxInstallationReader.IsCandidate).ToArray();
        var reports=new List<object>();
        foreach(var app in candidates)
        {
            try
            {
                var proof=await new FirefoxInstallationReader().ReadAsync(app,default);
                reports.Add(new { Admitted=true, app.Identity, app.InstalledVersion, NativeChannel=app.Channel, proof.Root, proof.Architecture, proof.Locale, proof.AgentId, proof.RegisterDefaultAgent, proof.DirectoryIdentity,
                    ProofFingerprint=Upracadabra.Core.AppUpdates.FirefoxVendorPolicy.Fingerprint(proof), proof.CustomFilesFingerprint });
            }
            catch(Exception error){reports.Add(new{Admitted=false,app.Identity,app.InstalledVersion,Error=error.Message,ErrorType=error.GetType().Name,error.HResult});}
        }
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory,"firefox-vendor-admission.json"),JsonSerializer.Serialize(new{ReadOnly=true,InstallerBytes=0,InstallerLaunches=0,OwnerJournalAccess=false,CandidateCount=candidates.Length,Reports=reports},new JsonSerializerOptions{WriteIndented=true}));
    }
}
