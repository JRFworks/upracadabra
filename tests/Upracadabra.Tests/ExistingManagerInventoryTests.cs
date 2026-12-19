using System.Text;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Managers;
using Upracadabra.Platform.Windows.Managers;
using Xunit;
namespace Upracadabra.Tests;
public sealed class ExistingManagerInventoryTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"Upracadabra-manager-fixture-"+Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now=new(2026,10,14,22,0,0,TimeSpan.Zero);
    private sealed class Clock:TimeProvider{public override DateTimeOffset GetUtcNow()=>Now;}
    private static byte[] Metadata(string id="fixture-app",string version="4.2.0",string ns="",string extra="")=>Encoding.UTF8.GetBytes($"<package xmlns=\"{ns}\"><metadata><id>{id}</id><version>{version}</version>{extra}</metadata></package>");
    private void Package(string id,string version="4.2.0",bool pending=false)
    {var dir=Path.Combine(root,"lib",id);Directory.CreateDirectory(dir);File.WriteAllBytes(Path.Combine(dir,id+".nuspec"),Metadata(id,version));if(pending)File.WriteAllText(Path.Combine(dir,".chocolateyPending"),"");}
    private ChocolateyPackageInventoryReader Reader=>new(root,new Clock());
    [Theory][InlineData("")][InlineData("http://schemas.microsoft.com/packaging/2015/06/nuspec.xsd")][InlineData("http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd")]
    public void SupportedNuspecKeepsPackageVersionSeparateFromProductAndLatest(string ns)
    {var p=ChocolateyNuspecMetadata.Parse(Metadata(ns:ns),"fixture-app","machine",Now);Assert.NotNull(p);Assert.Equal("4.2.0",p.PackageVersion);Assert.Null(p.InstalledProductVersion);Assert.Null(p.LatestVersion);Assert.Null(p.SourceId);Assert.Equal(UpdateOwnershipState.Unknown,p.Ownership);}
    [Theory][InlineData("4.2")][InlineData("4.2.0.1")][InlineData("4.2.0-beta.2")]
    public void PackageVersionTextIsPreservedWithoutProductVersionNormalization(string version)
    {Assert.Equal(version,ChocolateyNuspecMetadata.Parse(Metadata(version:version),"fixture-app","machine",Now)!.PackageVersion);}
    [Theory][InlineData("$version$")][InlineData("latest")][InlineData("Unknown")][InlineData("4.2 token")]
    public void UnresolvedVersionTokenDoesNotBecomeInstalledOrLatest(string version)
    {Assert.Null(ChocolateyNuspecMetadata.Parse(Metadata(version:version),"fixture-app","machine",Now));}
    [Fact] public void UrlsScriptsAuthorsAndPrivateFeedHintsAreNotProjectedOrExecuted()
    {var bytes=Metadata(extra:"<authors>Not installed publisher</authors><projectUrl>https://private.invalid/token</projectUrl><releaseNotes>Never project this</releaseNotes><script>Never execute this</script>");var p=ChocolateyNuspecMetadata.Parse(bytes,"fixture-app","machine",Now)!;var serialized=System.Text.Json.JsonSerializer.Serialize(p);Assert.DoesNotContain("private.invalid",serialized);Assert.DoesNotContain("Not installed publisher",serialized);Assert.DoesNotContain("Never",serialized);Assert.Null(p.SourceId);}
    [Theory][InlineData("<!DOCTYPE package [<!ENTITY x SYSTEM 'file:///C:/never-read'>]><package><metadata><id>fixture-app</id><version>&x;</version></metadata></package>")][InlineData("<package><metadata><id>fixture-app</id><id>other</id><version>1.0</version></metadata></package>")][InlineData("<package><metadata><id>fixture-app</id><version>1.0</version><version>2.0</version></metadata></package>")][InlineData("<package><metadata><ID>fixture-app</ID><version>1.0</version></metadata></package>")]
    public void UnsupportedXmlIsRejectedWithoutExternalResolution(string xml)
    {Assert.Null(ChocolateyNuspecMetadata.Parse(Encoding.UTF8.GetBytes(xml),"fixture-app","machine",Now));}
    [Fact] public void MismatchedIdNamespaceDepthAndSizeAreRejected()
    {
        Assert.Null(ChocolateyNuspecMetadata.Parse(Metadata("other"),"fixture-app","machine",Now));Assert.Null(ChocolateyNuspecMetadata.Parse(Metadata(ns:"https://unknown.invalid"),"fixture-app","machine",Now));
        Assert.Null(ChocolateyNuspecMetadata.Parse(new byte[1048577],"fixture-app","machine",Now));
        var deep="<package><metadata><id>fixture-app</id><version>1.0</version>"+string.Concat(Enumerable.Repeat("<x>",33))+string.Concat(Enumerable.Repeat("</x>",33))+"</metadata></package>";
        Assert.Null(ChocolateyNuspecMetadata.Parse(Encoding.UTF8.GetBytes(deep),"fixture-app","machine",Now));
    }
    [Fact] public async Task ReaderCollectsOnlyCurrentLibBookkeepingAndSkipsPendingPackages()
    {Package("fixture-app");Package("pending",pending:true);var bad=Path.Combine(root,"lib-bad","other");Directory.CreateDirectory(bad);File.WriteAllBytes(Path.Combine(bad,"other.nuspec"),Metadata("other"));var result=await Reader.ReadAsync(default);Assert.True(result.RootFound);Assert.True(result.CompleteWithinRoot);Assert.Equal("fixture-app",Assert.Single(result.Packages).PackageId);}
    [Fact] public async Task OneMalformedPackagePreservesOtherObservationsWithPartialCoverage()
    {Package("fixture-app");Package("broken");File.WriteAllText(Path.Combine(root,"lib","broken","broken.nuspec"),"<bad");var result=await Reader.ReadAsync(default);Assert.Single(result.Packages);Assert.False(result.CompleteWithinRoot);Assert.NotEmpty(result.CoverageWarnings);}
    [Fact] public async Task MissingDefaultRootDoesNotProveNoManagerOwner()
    {var result=await Reader.ReadAsync(default);Assert.False(result.RootFound);Assert.False(result.CompleteWithinRoot);Assert.Empty(result.Packages);}
    [Fact] public async Task CancellationDoesNotReadOrCreateASelectedRoot()
    {using var cts=new CancellationTokenSource();cts.Cancel();await Assert.ThrowsAsync<OperationCanceledException>(()=>Reader.ReadAsync(cts.Token));Assert.False(Directory.Exists(root));}
    [Fact] public async Task PackageFileSharingFailureRemainsPartialAndDoesNotProjectCommands()
    {Package("fixture-app");Package("busy");using var held=File.Open(Path.Combine(root,"lib","busy","busy.nuspec"),FileMode.Open,FileAccess.Read,FileShare.None);var result=await Reader.ReadAsync(default);Assert.Equal("fixture-app",Assert.Single(result.Packages).PackageId);Assert.False(result.CompleteWithinRoot);}
    [Fact] public async Task DirectoryBudgetIsExplicitlyPartial()
    {Directory.CreateDirectory(Path.Combine(root,"lib"));for(var i=0;i<2049;i++)Directory.CreateDirectory(Path.Combine(root,"lib","fixture-"+i));var result=await Reader.ReadAsync(default);Assert.False(result.CompleteWithinRoot);Assert.Contains(result.CoverageWarnings,w=>w.Contains("budget"));}
    [Fact] public async Task LinkedMetadataFileIsNotReadEvenWhenItHasAValidMatchingPackageId()
    {
        Package("fixture-app");var target=Path.Combine(root,"outside.nuspec");File.WriteAllBytes(target,Metadata("linked"));var dir=Path.Combine(root,"lib","linked");Directory.CreateDirectory(dir);
        Assert.True(CreateHardLink(Path.Combine(dir,"linked.nuspec"),target,IntPtr.Zero));var result=await Reader.ReadAsync(default);Assert.Equal("fixture-app",Assert.Single(result.Packages).PackageId);Assert.False(result.CompleteWithinRoot);
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]private static extern bool CreateHardLink(string name,string existing,IntPtr security);
    [Fact] public async Task PackageJunctionCannotReadMetadataOutsideSelectedLib()
    {
        Package("fixture-app");var target=Path.Combine(root,"outside");Directory.CreateDirectory(target);File.WriteAllBytes(Path.Combine(target,"redirected.nuspec"),Metadata("redirected"));var link=Path.Combine(root,"lib","redirected");
        var start=new System.Diagnostics.ProcessStartInfo("cmd.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var argument in new[]{"/c","mklink","/J",link,target})start.ArgumentList.Add(argument);
        using var process=System.Diagnostics.Process.Start(start)!;await process.WaitForExitAsync();Assert.Equal(0,process.ExitCode);
        try{var result=await Reader.ReadAsync(default);Assert.Equal("fixture-app",Assert.Single(result.Packages).PackageId);Assert.False(result.CompleteWithinRoot);}finally{Directory.Delete(link);}
    }
    [Fact] public async Task StaleOwnershipCannotGainACurrentManagerPlan()
    {Package("fixture-app");var old=OwnedRequest();var stale=new UpdatePlanningRequest(old.Installed,old.Goal,old.Ownership with{CheckedAt=Now-TimeSpan.FromMinutes(6)});Assert.Equal(UpdatePlanProbeState.Indeterminate,(await new ExistingManagerObservationPlanAdapter("chocolatey",UpdateAdapterKind.Chocolatey,Reader,new Clock()).PreparePlanAsync(stale,default)).State);}
    private static UpdatePlanningRequest OwnedRequest()
    {var app=new InstalledApp("fixture-copy","Fixture","Publisher","9.1","x64","machine","",["synthetic"]){ProductCode="fixture-code",InstallerType="inno",IdentityEvidence=[new("registry","fixture-code","Fixture","Publisher","9.1","machine","64")]};return new(app,new("Fixture.Product","10.0","",ReleaseAuthority.OfficialVendor),new(UpdateOwnershipState.Managed,UpdatePlanningRequest.Fingerprint(app),Now,"chocolatey","private-reviewed-source","fixture-app"));}
    [Fact] public async Task ExistingManagerAdapterDoesNotTurnBookkeepingIntoExecutionOrNativeFallback()
    {Package("fixture-app","4.2.0");var manager=new ExistingManagerObservationPlanAdapter("chocolatey",UpdateAdapterKind.Chocolatey,Reader,new Clock());var native=new CountingNative();var plan=await new TieredUpdatePlanner([native,manager],new Clock()).PrepareAsync(OwnedRequest(),default);Assert.Null(plan.Candidate);Assert.Equal(0,native.Calls);Assert.Contains(plan.Attempts,a=>a.AdapterId=="chocolatey"&&a.State==UpdatePlanProbeState.Unavailable);}
    [Fact] public async Task MissingOwnedPackageCannotRemoveOwnershipOrPermitFallback()
    {Directory.CreateDirectory(Path.Combine(root,"lib"));var adapter=new ExistingManagerObservationPlanAdapter("chocolatey",UpdateAdapterKind.Chocolatey,Reader,new Clock());var result=await adapter.PreparePlanAsync(OwnedRequest(),default);Assert.Equal(UpdatePlanProbeState.Indeterminate,result.State);Assert.Null(result.Candidate);}
    [Fact] public async Task UnmanagedRequestIsNotAdoptedBecausePackageNameMatches()
    {Package("fixture-app");var old=OwnedRequest();var request=new UpdatePlanningRequest(old.Installed,old.Goal,new(UpdateOwnershipState.NoSupportedManager,old.SnapshotFingerprint,Now));var result=await new ExistingManagerObservationPlanAdapter("chocolatey",UpdateAdapterKind.Chocolatey,Reader,new Clock()).PreparePlanAsync(request,default);Assert.Equal(UpdatePlanProbeState.NotOwned,result.State);Assert.Null(result.Candidate);}
    private sealed class CountingNative:IUpdatePlanAdapter
    {public int Calls;public string Id=>"winget";public UpdateAdapterKind Kind=>UpdateAdapterKind.WinGet;public Task<UpdatePlanProbe> PreparePlanAsync(UpdatePlanningRequest r,CancellationToken ct){Calls++;return Task.FromResult(new UpdatePlanProbe(UpdatePlanProbeState.NotApplicable,"fixture"));}}
    public void Dispose(){var full=Path.GetFullPath(root);if(!full.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(full).StartsWith("Upracadabra-manager-fixture-",StringComparison.Ordinal))throw new InvalidOperationException("Unsafe fixture cleanup");if(Directory.Exists(full))Directory.Delete(full,true);}
}
