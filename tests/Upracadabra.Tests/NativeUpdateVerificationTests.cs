using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class NativeUpdateVerificationTests
{
    static AppRow Row=>new(new InstalledApp("family:fixture","Fixture","Publisher","1.2.3.0","x64","user","",["fixture"])
        {PackageFamilyName="Fixture_family",InstallerType="msix"},
        new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,"Fixture.Package","2.0","","unknown","unknown",null)
            {Scope="user"},VersionRelation.Greater,DateTimeOffset.UtcNow,"fixture"),AppStatus.UpdateAvailable,false);
    static FreshInstalledUpdateFacts Facts(string version)=>new(version,"","user","x64","msix",true);
    static AppUpdateResult Complete(FreshInstalledUpdateFacts facts,VersionRelation relation,NativeInstallOutcome? native=null)
    {
        var row=Row;
        var verified=NativeUpdatePolicy.VerifyUpdatedInstallation(row,facts,relation);
        return NativeUpdateVerification.Complete(row,native??new("Ok",0,0),verified,facts,relation,null);
    }
    [Theory][InlineData("1.2.3.0")][InlineData("1.9.0.0")]
    public void NativeOkWithActiveVersionBelowTargetIsNotUpdated(string version)
    {
        var result=Complete(Facts(version),VersionRelation.Less);
        Assert.False(result.VerifiedUpdated);Assert.Equal("NotUpdated",result.Status);
        Assert.Null(result.PreparationFailure);
        Assert.Equal(BatchItemDisposition.PendingActivation,BatchItemOutcome.Classify(result));
        Assert.Contains(version,result.Message);Assert.Contains("Close the app",result.Message);
        Assert.DoesNotContain("Installed;",result.Message);
        Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted,result.CompletionEvidence);
    }
    [Theory][InlineData("1.2.3.0",VersionRelation.Equal)][InlineData("1.9.0.0",VersionRelation.Unknown)]
    public void EqualMappingWithoutRawChangeOrUnknownComparisonCannotProveUpdate(string version,VersionRelation relation)
    {var result=Complete(Facts(version),relation);Assert.False(result.VerifiedUpdated);Assert.Equal("VerificationFailed",result.Status);}
    [Theory][InlineData("")][InlineData("Unknown")]
    public void MissingRawVersionCannotBecomeAnActiveVersionClaim(string version)
    {var result=Complete(Facts(version),VersionRelation.Less);Assert.False(result.VerifiedUpdated);Assert.Equal("VerificationFailed",result.Status);}
    [Theory][InlineData("identity")][InlineData("scope")][InlineData("architecture")][InlineData("channel")]
    public void MismatchedFreshFactsCannotClaimAnExactActiveVersion(string mismatch)
    {
        var facts=Facts("1.9.0.0");
        facts=mismatch switch{"identity"=>facts with{IdentifiersMatch=false},"scope"=>facts with{Scope="machine"},
            "architecture"=>facts with{Architecture="x86"},_=>facts with{Channel="preview"}};
        var result=Complete(facts,VersionRelation.Less);
        Assert.False(result.VerifiedUpdated);Assert.Equal("VerificationFailed",result.Status);
        Assert.NotNull(result.PreparationFailure);
    }
    [Theory][InlineData("2.0.0.0",VersionRelation.Equal)][InlineData("3.0.0.0",VersionRelation.Greater)]
    public void ProvenActiveTargetOrNewerVersionCanReportSuccess(string version,VersionRelation relation)
    {var result=Complete(Facts(version),relation);Assert.True(result.VerifiedUpdated);Assert.Equal(BatchItemDisposition.Updated,BatchItemOutcome.Classify(result));}
    [Theory][InlineData(false)][InlineData(true)]
    public void NativeErrorCodesSurviveWhetherFreshVerificationSucceeds(bool updated)
    {
        var result=Complete(Facts(updated?"2.0.0.0":"1.2.3.0"),updated?VersionRelation.Equal:VersionRelation.Less,
            new("InstallError",unchecked((int)0x80073D02),0x80073D02u,true));
        Assert.Equal(updated,result.VerifiedUpdated);Assert.Equal("InstallError",result.Status);
        Assert.Equal(unchecked((int)0x80073D02),result.HResult);Assert.Equal(0x80073D02u,result.InstallerCode);Assert.True(result.RestartReported);
    }
}
