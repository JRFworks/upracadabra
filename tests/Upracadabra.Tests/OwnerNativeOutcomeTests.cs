using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class OwnerNativeOutcomeTests
{
    [Theory][InlineData(false)][InlineData(true)] public async Task PackagedServicePermissionFailureKeepsNativeCodeAndExplainsActualFailure(bool installerField)
    {
        const int code=unchecked((int)0x80073D28);
        var nativeHr=installerField?unchecked((int)0x8A150006):code;var installerCode=installerField?unchecked((uint)code):0u;
        var result=await NativeUpdateOperationRunner.RunAsync(
            _=>new(Task.FromResult(new NativeInstallOutcome("InstallError",nativeHr,installerCode)),()=>null,()=>throw new InvalidOperationException("No cancellation requested")),
            _=>Task.FromResult(new AppUpdateResult(false,"Old installation remains.","InstallError",nativeHr,installerCode)),
            new Progress<AppUpdateProgress>(),default);
        Assert.False(result.VerifiedUpdated);Assert.Equal("InstallError",result.Status);Assert.Equal(nativeHr,result.HResult);Assert.Equal(installerCode,result.InstallerCode);
        Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted,result.CompletionEvidence);
        Assert.Equal(BatchItemDisposition.Failed,BatchItemOutcome.Classify(result));
        Assert.Contains("administrator",result.Message,StringComparison.OrdinalIgnoreCase);
    }

    [Fact] public async Task NativeOkWithFailedVerificationIsFailureAndDoesNotBlockDifferentApp()
    {
        var root=Path.Combine(Path.GetTempPath(),"Upracadabra-verification-"+Guid.NewGuid().ToString("N"));
        try
        {
            var now=DateTimeOffset.UtcNow;
            UpdatePlanningRequest Request(string id)
            {
                var app=new Upracadabra.Core.Inventory.InstalledApp(id,"Fixture "+id,"Publisher","1.0","x64","user","",["fixture"])
                    {ProductCode=id,InstallerType="exe",IdentityEvidence=[new("registry",id,"Fixture "+id,"Publisher","1.0","user","64")]};
                return new(app,new("Fixture."+id,"2.0","",ReleaseAuthority.CommunityCatalog){VersionKind=UpdateVersionKind.NativePackage},
                    new(UpdateOwnershipState.Unknown,UpdatePlanningRequest.Fingerprint(app),now));
            }
            var request=Request("alpha");
            var target=new UpdatePlanCandidate("winget",request.SnapshotFingerprint,request.Goal,ManifestResolver.PublicSourceId,
                "Fixture.alpha","2.0","1.0","user","x64",VersionRelation.Greater,UpdateExecutionAuthority.NativeInstalledBinding,now);
            var journal=new FileUpdateAttemptJournal(root);
            var result=await new UpdateAttemptCoordinator(journal).ExecuteAsync(request,target,()=>
                NativeUpdateOperationRunner.RunAsync(_=>new(Task.FromResult(new NativeInstallOutcome("Ok")),()=>null,()=>{}),
                    _=>throw new System.Runtime.InteropServices.COMException("Expired native source",unchecked((int)0x8007139F)),
                    new Progress<AppUpdateProgress>(),default),default);
            Assert.False(result.VerifiedUpdated);
            Assert.Equal("VerificationFailed",result.Status);
            Assert.Equal(BatchItemDisposition.Failed,BatchItemOutcome.Classify(result));
            Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted,result.CompletionEvidence);
            Assert.Equal(unchecked((int)0x8007139F),result.PreparationFailure?.NativeHResult);
            var beta=Request("beta");
            await new UpdateAttemptCoordinator(new FileUpdateAttemptJournal(root)).EnsureClearAsync(beta.Installed,default);
            var betaTarget=new UpdatePlanCandidate("winget",beta.SnapshotFingerprint,beta.Goal,ManifestResolver.PublicSourceId,
                "Fixture.beta","2.0","1.0","user","x64",VersionRelation.Greater,UpdateExecutionAuthority.NativeInstalledBinding,now);
            var next=await new UpdateAttemptCoordinator(new FileUpdateAttemptJournal(root)).ExecuteAsync(beta,betaTarget,()=>
                NativeUpdateOperationRunner.RunAsync(_=>new(Task.FromResult(new NativeInstallOutcome("Ok")),()=>null,()=>{}),
                    _=>Task.FromResult(new AppUpdateResult(true,"Exact active fixture target verified.","Ok")),
                    new Progress<AppUpdateProgress>(),default),default);
            Assert.True(next.VerifiedUpdated);
            Assert.Single((await new FileUpdateAttemptJournal(root).ReadAsync(default)).Attempts);
            await Assert.ThrowsAsync<AppUpdatePreparationException>(()=>
                new UpdateAttemptCoordinator(new FileUpdateAttemptJournal(root)).EnsureClearAsync(request.Installed,default));
        }
        finally { if(Directory.Exists(root))Directory.Delete(root,true); }
    }
    [Fact] public async Task NativeOkWithUnverifiedObservationCannotClaimInstalled()
    {
        var result=await NativeUpdateOperationRunner.RunAsync(
            _=>new(Task.FromResult(new NativeInstallOutcome("Ok")),()=>null,()=>{}),
            _=>Task.FromResult(new AppUpdateResult(false,"The reviewed version was not verified.","Ok")),
            new Progress<AppUpdateProgress>(),default);
        Assert.False(result.VerifiedUpdated);
        Assert.Equal("VerificationFailed",result.Status);
        Assert.Equal(BatchItemDisposition.Failed,BatchItemOutcome.Classify(result));
    }
}
