using System.Security.Cryptography;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates.Elevation;
namespace Upracadabra.Platform.Windows.AppUpdates;
public sealed class WindowsFirefoxVendorEnvironment(IFirefoxInstallationReader? reader=null):IFirefoxVendorEnvironment
{
    private readonly IFirefoxInstallationReader reader=reader??new FirefoxInstallationReader();
    public Task<FirefoxInstallationProof> ReadAsync(InstalledApp app,CancellationToken ct)=>reader.ReadAsync(app,ct);
    public void RequireClosed(string root)=>reader.RequireClosed(root);
    public async Task<AppUpdateResult> ExecuteAsync(AppUpdateReview review,FirefoxVendorMetadata metadata,IProgress<AppUpdateProgress> progress,CancellationToken ct)
    {
        FirefoxVendorBackend.RequireReview(review);
        if(!WindowsProcessIdentity.IsElevated()||!WindowsProcessIdentity.IsProtectedInstallation(Environment.ProcessPath!))return NoStart("The authenticated protected helper is required.");
        var receipt=review.VendorReceipt!;var original=review.Row.Installed.FirefoxInstallation!;bool started=false;uint? code=null;var monitor=new FirefoxInstallMonitor();var verified=false;
        string? stageParent=null,stageName=null,stageIdentity=null,installerIdentity=null;
        try
        {
            if(await reader.ReadAsync(review.Row.Installed,ct)!=original)return NoStart("Firefox privacy or installation facts changed. Review again.");
            reader.RequireClosed(original.Root);
            // Staging inherits the protected application directory ACL. No broad ACL changes or user-supplied paths.
            var parent=Path.Combine(AppContext.BaseDirectory,"vendor-staging");
            using var parentLease=JournalFileAccess.AcquireRoot(parent,true);
            FirefoxInstallationReader.RequireProtected(parent,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            // Bounded retained stage slots: never overwrite or clear an uncertain prior installer.
            if(Directory.EnumerateFileSystemEntries(parent).Take(5).Count()>=4)
                return NoStart("The protected vendor staging slots are full. Check prior attempts before using the official page.");
            stageParent=parent;stageName=Guid.NewGuid().ToString("N");
            var path=Path.Combine(parent,stageName);using var stage=JournalFileAccess.AcquireRoot(path,true);stageIdentity=JournalFileAccess.DirectoryIdentity(stage);
            string identity;
            await using(var output=JournalFileAccess.OpenVendorFile(stage,"installer.exe",create:true))
            {
                identity=JournalFileAccess.Identity(output.SafeFileHandle);installerIdentity=identity;
                await metadata.DownloadAsync(receipt,output,progress,ct);output.Flush(true);
            }
            // Reopen under held protected ancestry, require the identical file, and rehash before trust/launch.
            // The held read handle denies writes/deletion from this point through owned tree completion.
            using var installer=JournalFileAccess.OpenVendorFile(stage,"installer.exe");
            FirefoxInstallationReader.RequireProtected(path,Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            if(JournalFileAccess.Identity(installer.SafeFileHandle)!=identity||installer.Length!=receipt.Size
                ||!Convert.ToHexString(await SHA512.HashDataAsync(installer,ct)).Equals(receipt.Sha512,StringComparison.OrdinalIgnoreCase)
                ||!MozillaAuthenticode.Verify(Path.Combine(path,"installer.exe")))return NoStart("Mozilla installer integrity or publisher verification failed.");
            var fresh=await reader.ReadAsync(review.Row.Installed,ct);
            if(fresh!=original)return NoStart("Firefox settings or installation changed. Review again.");
            using var installationRoot=JournalFileAccess.AcquireRoot(original.Root,false);
            if(JournalFileAccess.DirectoryIdentity(installationRoot)!=original.DirectoryIdentity)return NoStart("Firefox installation directory changed.");
            reader.RequireClosed(original.Root);ct.ThrowIfCancellationRequested();
            code=await OwnedVendorInstaller.RunAsync(Path.Combine(path,"installer.exe"),receipt.Recipe,path,()=>{started=true;progress.Report(new(AppUpdatePhase.Installing));},job=>monitor.Observe(()=>FirefoxProcessGuard.RequireNoExternalBrowser(original,job)));
            progress.Report(new(AppUpdatePhase.PostInstall));
            // A race that starts Firefox must not turn an incomplete /PreventRebootRequired installation into success.
            reader.RequireClosed(original.Root);
            var inventory=await reader.ReadRegistrationsAsync(CancellationToken.None);
            var candidates=inventory.Apps.Where(x=>x.IdentityEvidence.Any(w=>w.PayloadRoot?.TrimEnd('\\').Equals(original.Root,StringComparison.OrdinalIgnoreCase)==true)).ToArray();
            if(candidates.Length==1)
            {
                var successor=candidates[0];var proof=await reader.ReadAsync(successor,CancellationToken.None);
                if(monitor.CanVerifySuccess(code.Value,()=>FirefoxSuccessorPolicy.Verify(review,inventory,successor,proof))){verified=true;return new(true,"Firefox was updated and the same installation was verified.","Ok",InstallerCode:code){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted};}
            }
            return new(false,"Mozilla's installer finished, but the exact updated installation could not be verified. Check Firefox before retrying.","Unverified",InstallerCode:code){CompletionEvidence=UpdateCompletionEvidence.NativeOperationCompleted,ReconciliationRequired=true};
        }
        catch(OperationCanceledException)when(!started){return NoStart("Update canceled. No installer started.") with{Status="Cancelled"};}
        catch(Exception error)
        {
            return started?new(false,"Firefox's update could not be verified. Keep this attempt for reconciliation.","Unverified",error.HResult,code){CompletionEvidence=code is null?UpdateCompletionEvidence.Unknown:UpdateCompletionEvidence.NativeOperationCompleted,ReconciliationRequired=true}
                :NoStart("Firefox update preparation failed. No installer started.") with{HResult=error.HResult};
        }
        finally
        {
            // All stage/installer handles above are disposed first. Failed cleanup never changes the truthful update result.
            if(stageParent is not null&&stageName is not null&&stageIdentity is not null)
                try{JournalFileAccess.ReleaseVendorStage(stageParent,stageName,stageIdentity,installerIdentity,!started||verified);}catch(Exception){/* Cleanup cannot override completed/uncertain execution evidence. */}
        }
    }
    private static AppUpdateResult NoStart(string text)=>new(false,text,"NotStarted"){CompletionEvidence=UpdateCompletionEvidence.NoMutation};
}
