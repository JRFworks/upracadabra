using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public sealed class AppUpdateReviewRegressionTests
{
    private static AppRow Row=>new(new("fixture","Example","Publisher","1.0",null,"machine","",["fixture"]){ProductCode="fixture",InstallerType="exe"},
        new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,"Example.App","2.0","","x64","exe",null){Scope="machine",IsApplicable=true},VersionRelation.Greater,DateTimeOffset.UtcNow,"fixture"),AppStatus.UpdateAvailable,false);
    [Fact]public void NativeFreshFactsMustMatchExactReview()
    {var row=Row with{Installed=Row.Installed with{Architecture="x64"}};var facts=new FreshInstalledUpdateFacts("1.0","","machine","x64","exe",true);Assert.True(AppUpdateGuards.MatchesReviewedInstallation(row,facts));
        foreach(var changed in new[]{facts with{Version="1.1"},facts with{Channel="beta"},facts with{Scope="user"},facts with{Architecture="x86"},facts with{Architecture="unknown"},facts with{InstallerType="msi"},facts with{IdentifiersMatch=false}})
            Assert.False(AppUpdateGuards.MatchesReviewedInstallation(row,changed));}
    [Fact]public void PostInstallSourceTermsCannotBeBroadened()
    {UpdateAgreement[] terms=[new("Terms","Exact reviewed text","https://example.test")];Assert.True(AppUpdateGuards.CanAcceptReviewedSource(terms,[..terms]));
        Assert.False(AppUpdateGuards.CanAcceptReviewedSource(terms,[new("Terms","Changed text","https://example.test")]));
        Assert.False(AppUpdateGuards.CanAcceptReviewedSource([],terms));}
    [Fact]public void UnknownInstalledArchitectureIsValidForNativeSelection()
    {var facts=new FreshInstalledUpdateFacts("1.0","","machine","unknown","exe",true);Assert.True(AppUpdateGuards.MatchesReviewedInstallation(Row,facts));}
    [Fact]public void CompatibleFreshGenericExeCanBindToNullsoftInstaller()
    {var row=Row with{Catalog=Row.Catalog with{Latest=Row.Catalog.Latest! with{InstallerType="nullsoft"}}};Assert.True(AppUpdateGuards.MatchesReviewedInstallation(row,new("1.0","","machine","x64","exe",true)));}
    [Fact]public void KnownInstalledArchitectureStillCannotChange()
    {var row=Row with{Installed=Row.Installed with{Architecture="x64"}};Assert.False(AppUpdateGuards.MatchesReviewedInstallation(row,new("1.0","","machine","unknown","exe",true)));Assert.False(AppUpdateGuards.MatchesReviewedInstallation(row,new("1.0","","machine","x86","exe",true)));}
    [Fact]public void MissingClassicScopeCannotBeFilledByTheRequestedInstallerScope()
    {var row=Row with{Installed=Row.Installed with{Scope=null}};Assert.False(AppUpdateGuards.MatchesReviewedInstallation(row,new("1.0","","machine","x64","exe",true)));}
    [Fact]public void KnownInstalledTechnologyCannotChangeDuringPreparation()
    {Assert.False(AppUpdateGuards.MatchesReviewedInstallation(Row,new("1.0","","machine","x64","nullsoft",true)));}
    [Theory][InlineData("x86")][InlineData("arm64")]
    public void NativeSelectionDoesNotTreatCatalogInspectorArchitectureAsInstalledFact(string architecture)
    {
        var row=Row with {Installed=Row.Installed with {Architecture=architecture}};
        Assert.True(AppUpdateGuards.MatchesReviewedInstallation(row,new("1.0","","machine",architecture,"exe",true)));
    }
    [Fact]public void NativeSelectionDoesNotTreatCatalogInspectorTypeAsInstalledFact()
    {
        var row=Row with {Catalog=Row.Catalog with {Latest=Row.Catalog.Latest! with {InstallerType="unknown"}}};
        Assert.True(AppUpdateGuards.MatchesReviewedInstallation(row,new("1.0","","machine","unknown","exe",true)));
    }
    [Fact]public void ClosingAMonitorRetainsProcessUntilActualNativeCompletion()
    {var lifetime=new AppUpdateMonitorLifetime();lifetime.MonitorClosed(true);Assert.True(lifetime.HoldsProcess);
        lifetime.NativeOperationCompleted();Assert.False(lifetime.HoldsProcess);lifetime.MonitorClosed(false);Assert.False(lifetime.HoldsProcess);}
}
