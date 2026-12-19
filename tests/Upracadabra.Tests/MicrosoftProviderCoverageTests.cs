using System.Net;
using System.Text;
using System.Text.Json;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Xunit;
namespace Upracadabra.Tests;
public sealed class MicrosoftProviderCoverageTests
{
    [Theory][InlineData("Microsoft.PowerToys","microsoft/PowerToys")][InlineData("Microsoft.PowerShell","PowerShell/PowerShell")]
    public void DefaultCompositionRegistersExactMicrosoftMappings(string native,string repo)
    {Assert.Contains(DefaultMetadataProviders.Mappings,m=>m.NativePackageId==native&&m.PackageId==repo&&m.NativeSourceId==ManifestResolver.PublicSourceId&&m.NativeChannel==""&&m.ProviderId==GitHubReleaseProvider.Id);}
    private static string Feed(string repo,bool prerelease=false)=>JsonSerializer.Serialize(new{id=17,url=$"https://api.github.com/repos/{repo}/releases/17",html_url=$"https://github.com/{repo}/releases/tag/v2.0",tag_name="v2.0",draft=false,prerelease,published_at="2020-01-01T00:00:00Z",assets=new[]{new{browser_download_url="https://evil.invalid/installer.exe"}}});
    [Theory][InlineData("microsoft/PowerToys","https://learn.microsoft.com/en-us/windows/powertoys/install")][InlineData("PowerShell/PowerShell","https://learn.microsoft.com/en-us/powershell/scripting/install/install-powershell-on-windows")]
    public async Task OfficialStableObservationUsesFixedRepositoryAndPageWithoutAssetAuthority(string repo,string page)
    {var handler=new Handler(Feed(repo));using var client=new BoundedMetadataClient(handler);var b=new ProviderBinding(GitHubReleaseProvider.Id,"github.com",repo,"","exact","machine","x64","code",null);var result=await new GitHubReleaseProvider(client).ObserveAsync(b,"1.0",default);Assert.Equal("2.0",result.Version);Assert.Equal(VersionRelation.Greater,result.Relation);Assert.Equal(new Uri(page),result.OfficialPage);Assert.Equal($"https://api.github.com/repos/{repo}/releases/latest",handler.Last);}
    [Theory][InlineData("microsoft/PowerToys")][InlineData("PowerShell/PowerShell")]
    public async Task MovedOrPrereleaseMicrosoftMetadataCannotBecomeCurrent(string repo)
    {foreach(var body in new[]{Feed("other/repo"),Feed(repo,true)}){using var client=new BoundedMetadataClient(new Handler(body));var result=await new GitHubReleaseProvider(client).ObserveAsync(new(GitHubReleaseProvider.Id,"github.com",repo,"","exact","machine","x64","code",null),"1.0",default);Assert.Equal(ObservationState.Failed,result.State);Assert.Null(result.Version);Assert.Null(result.OfficialPage);}}
    [Theory][InlineData("Microsoft.PowerToys","microsoft/PowerToys")][InlineData("Microsoft.PowerShell","PowerShell/PowerShell")]
    public async Task NewVendorObservationPreservesNativeExecutableVersionAndAcquisitionPolicy(string native,string repo)
    {
        using var client=new BoundedMetadataClient(new Handler(Feed(repo)));var mapping=DefaultMetadataProviders.Mappings.Single(m=>m.NativePackageId==native);
        var app=new InstalledApp("instance","Synthetic product","Synthetic publisher","1.0","x64","machine","",["fixture"]){ProductCode="code",InstallerType="exe"};
        var result=await new ProviderCatalogResolver(new Catalog(native),[new GitHubReleaseProvider(client)],[mapping]).ResolveAsync(app,default);
        Assert.Equal("2.0",result.DisplayLatest?.Version);Assert.Equal("1.5",result.Latest?.Version);Assert.Equal(native,result.NativeBinding?.PackageId);Assert.Null(result.Latest?.InstallerUri);Assert.Equal(DownloadKind.OfficialPage,result.Link.Kind);Assert.Equal(new Uri("https://example.com/downloads/"),result.Link.Uri);Assert.Equal("1.0",app.InstalledVersion);
    }
    private sealed class Catalog(string id):IReadOnlyCatalog
    {public Task<Uri?> GetOfficialPageAsync(ReleaseMetadata r,CancellationToken ct)=>Task.FromResult<Uri?>(new("https://example.com/downloads/"));public Task<IReadOnlyList<string>> FindIdentityAsync(string? code,string? family,CancellationToken ct)=>Task.FromResult<IReadOnlyList<string>>([id]);public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source,string package,string arch,CancellationToken ct)=>Task.FromResult<IReadOnlyList<ReleaseMetadata>>([new(source,package,"1.5","",arch,"exe",new("https://example.com/native-1.5.exe"))]);public VersionRelation CompareVersions(ReleaseMetadata r,string installed)=>NumericReleaseVersion.Compare(r.Version,installed);public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata r,string scope,string type,CancellationToken ct)=>Task.FromResult(r with{Scope=scope});}
    private sealed class Handler(string body):HttpMessageHandler
    {public string? Last;protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Last=request.RequestUri!.AbsoluteUri;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(body,Encoding.UTF8,"application/json"),RequestMessage=request});}}
}
