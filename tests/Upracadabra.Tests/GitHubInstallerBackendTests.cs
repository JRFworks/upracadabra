using System.Net;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class GitHubInstallerBackendTests
{
 private sealed class Http:HttpMessageHandler
 {
  public byte[] Installer=Encoding.UTF8.GetBytes("Illustrative installer bytes; never execute.");
  public string? BadHash,WrongRepo;public string Tag="v0.1.12";public bool EmptyList;public bool Prerelease,FailDownload,MissingRelease;public int Downloads;
  public InstallerReleaseManifest Manifest=>new(1,"JRF.Upracadabra","0.1.12","win-x64-stable","x64",InstallerReleaseManifest.AssetName("0.1.12"),Installer.Length,BadHash??Convert.ToHexString(SHA256.HashData(Installer)));
  protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
  {
   var uri=request.RequestUri!;HttpResponseMessage response;
   var prefix="https://github.com/"+(WrongRepo??"JRFworks/upracadabra")+"/releases/download/v0.1.12/";
   if(uri.AbsoluteUri=="https://api.github.com/repos/JRFworks/upracadabra/releases?per_page=1" && EmptyList)
    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=request,Content=new StringContent("[]")});
   if(uri.Host=="api.github.com"&&MissingRelease)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound){RequestMessage=request});
   if(uri.Host=="api.github.com")response=new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{tag_name=Tag,draft=false,prerelease=Prerelease,body="Fixture notes",assets=new[]{new{name="upracadabra-win-x64-stable.json",browser_download_url=prefix+"upracadabra-win-x64-stable.json",size=1024},new{name=Manifest.FileName,browser_download_url=prefix+Manifest.FileName,size=Installer.Length}}}))};
   else if(uri.AbsolutePath.EndsWith(".json"))response=new(HttpStatusCode.OK){Content=new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(Manifest))};
   else{Downloads++;response=new(FailDownload?HttpStatusCode.ServiceUnavailable:HttpStatusCode.OK){Content=new ByteArrayContent(Installer)};}
   response.RequestMessage=request;return Task.FromResult(response);
  }
 }
 private sealed class Verify:IInstallerFileVerifier
 {
  public InstallerSignatureState State=InstallerSignatureState.TrustedSigned;
  public Task<InstallerSignatureState> VerifyAsync(string p,InstallerReleaseManifest m,CancellationToken ct)=>Task.FromResult(State);
 }
 private sealed class Launch:IInstallerLauncher{public int Calls;public InstallerHandoffResult Result=InstallerHandoffResult.Started;public Task<InstallerHandoffResult> LaunchAsync(string p,CancellationToken ct){Calls++;return Task.FromResult(Result);}}
 private static SelfUpdatePolicy Policy=>new("JRF.Upracadabra","win-x64-stable","x64","0.1.11",OwnReleaseSources.PublicRepository);
 private sealed class Fixture:IDisposable
 {
  public string Directory=Path.Combine(Path.GetTempPath(),"Upracadabra-own-update-"+Guid.NewGuid());public Http Http=new();public Launch Launcher=new();public GitHubInstallerUpdateBackend Backend;
  public Verify Verifier=new();
  public Fixture(){Backend=new(Policy,new HttpClient(Http),Directory,Verifier,Launcher);}
  public void Dispose(){if(System.IO.Directory.Exists(Directory))System.IO.Directory.Delete(Directory,true);}
 }
 [Fact]public async Task UnsignedDownloadIsRejectedAndRemovedEvenWithMatchingHash()
 {
  using var f=new Fixture();
  var offer=(await f.Backend.CheckAsync(CancellationToken.None))!;
  f.Verifier.State=InstallerSignatureState.Unsigned;
  await Assert.ThrowsAsync<InvalidDataException>(()=>f.Backend.DownloadAndValidateAsync(offer,null,CancellationToken.None));
  Assert.Empty(Directory.EnumerateFiles(f.Directory));
  Assert.Equal(0,f.Launcher.Calls);
 }
 [Fact]public async Task SignatureMustStillBeTrustedAtHandoff()
 {
  using var f=new Fixture();
  var offer=(await f.Backend.CheckAsync(CancellationToken.None))!;
  await f.Backend.DownloadAndValidateAsync(offer,null,CancellationToken.None);
  f.Verifier.State=InstallerSignatureState.Unsigned;
  await Assert.ThrowsAsync<InvalidDataException>(()=>f.Backend.LaunchInstallerAsync(offer,CancellationToken.None));
  Assert.Equal(0,f.Launcher.Calls);
 }
 [Theory]
 [InlineData("v0.1.11")]
 [InlineData("v0.1.9")]
 public async Task OlderOrEqualReleaseIsInformationalOnly(string tag)
 {
  using var f=new Fixture();
  f.Http.Tag=tag;
  using var controller=new OwnUpdateController(new(f.Backend,Policy,()=>true));
  await controller.CheckAsync();
  Assert.Equal(tag[1..],controller.PublishedVersion);
  Assert.Null(controller.Offer);
  Assert.False(controller.CheckFailed);
  await controller.InstallAsync();
  Assert.Equal(0,f.Http.Downloads);
  Assert.Equal(0,f.Launcher.Calls);
 }
 [Fact]
 public async Task EmptyPublicReleaseListIsDistinctFromAnUnreachableRepository()
 {
  using var f=new Fixture();
  using var controller=new OwnUpdateController(new(f.Backend,Policy,()=>true));
  await controller.CheckAsync();
  Assert.NotNull(controller.Offer);
  f.Http.MissingRelease=f.Http.EmptyList=true;
  await controller.CheckAsync();
  Assert.Null(controller.Offer);
  Assert.Null(controller.PublishedVersion);
  Assert.False(controller.CheckFailed);
  Assert.Equal(0,f.Http.Downloads);
 }
 [Theory]
 [InlineData("v0.1")]
 [InlineData("v00.1.10")]
 [InlineData("v0.1.10.1")]
 [InlineData("0.1.10")]
 [InlineData("v0.1.12-preview")]
 [InlineData("v0.01.10")]
 [InlineData("v0.0.65536")]
 [InlineData("v0.1.11.0")]
 public async Task UnrecognizedTagCannotClaimAnAppIsCurrent(string tag)
 {
  using var f=new Fixture();
  f.Http.Tag=tag;
  await Assert.ThrowsAsync<InvalidDataException>(()=>f.Backend.CheckAsync(default));
  Assert.Null(f.Backend.PublishedVersion);
  Assert.Equal(0, f.Http.Downloads);
 }
 [Fact]public async Task CheckReturnsExactOfferWithoutInstallerBytes(){using var f=new Fixture();var offer=await f.Backend.CheckAsync(CancellationToken.None);Assert.Equal("0.1.12",offer?.Version);Assert.Equal(0,f.Http.Downloads);Assert.False(System.IO.Directory.Exists(f.Directory));}
 [Fact]public async Task OtherRepositoryAssetIsRejectedBeforeDownload(){using var f=new Fixture();f.Http.WrongRepo="SomeoneElse/app";await Assert.ThrowsAsync<InvalidDataException>(()=>f.Backend.CheckAsync(CancellationToken.None));Assert.Equal(0,f.Http.Downloads);}
 [Fact]public async Task PrereleaseIsNotAnInstallOffer(){using var f=new Fixture();f.Http.Prerelease=true;Assert.Null(await f.Backend.CheckAsync(CancellationToken.None));}
 [Fact]public async Task ExactDownloadIsStoredAndHashVerified(){using var f=new Fixture();var offer=(await f.Backend.CheckAsync(CancellationToken.None))!;await f.Backend.DownloadAndValidateAsync(offer,null,CancellationToken.None);Assert.Equal(f.Http.Installer,File.ReadAllBytes(Path.Combine(f.Directory,f.Http.Manifest.FileName)));Assert.Equal(0,f.Launcher.Calls);}
 [Fact]public async Task IncorrectHashCannotLaunch(){using var f=new Fixture();f.Http.BadHash=new string('F',64);var offer=(await f.Backend.CheckAsync(CancellationToken.None))!;await Assert.ThrowsAsync<InvalidDataException>(()=>f.Backend.DownloadAndValidateAsync(offer,null,CancellationToken.None));Assert.Equal(0,f.Launcher.Calls);}
 [Fact]public async Task UncheckedTokenCannotDownload(){using var f=new Fixture();var offer=new SelfUpdateOffer(Guid.NewGuid(),Policy.PackageId,"0.1.12",Policy.Channel,Policy.Architecture,Policy.FeedDirectory);await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Backend.DownloadAndValidateAsync(offer,null,CancellationToken.None));Assert.Equal(0,f.Http.Downloads);}
 [Fact]public async Task ControllerReportsOnlyInstallerHandoff(){using var f=new Fixture();var model=new OwnUpdateController(new(f.Backend,Policy,()=>true));await model.CheckAsync();await model.InstallAsync();Assert.True(model.InstallerHandoffStarted);Assert.Contains("installer",model.Message,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("Restarting",model.Message,StringComparison.OrdinalIgnoreCase);}
 [Fact]public async Task UacCancellationRetainsOfferWithoutSuccessClaim(){using var f=new Fixture();f.Launcher.Result=InstallerHandoffResult.Cancelled;var model=new OwnUpdateController(new(f.Backend,Policy,()=>true));await model.CheckAsync();await model.InstallAsync();Assert.False(model.InstallerHandoffStarted);Assert.True(model.OfferVisible);Assert.Contains("cancel",model.Message,StringComparison.OrdinalIgnoreCase);}
 [Fact]public async Task StagingFailureNeverLaunches(){using var f=new Fixture();f.Http.FailDownload=true;var offer=(await f.Backend.CheckAsync(CancellationToken.None))!;await Assert.ThrowsAsync<HttpRequestException>(()=>f.Backend.DownloadAndValidateAsync(offer,null,CancellationToken.None));Assert.Equal(0,f.Launcher.Calls);}

 [Fact]public async Task TamperedStagedInstallerCannotLaunch(){using var f=new Fixture();var offer=(await f.Backend.CheckAsync(CancellationToken.None))!;await f.Backend.DownloadAndValidateAsync(offer,null,CancellationToken.None);var path=Path.Combine(f.Directory,f.Http.Manifest.FileName);var bytes=File.ReadAllBytes(path);bytes[0]^=1;File.WriteAllBytes(path,bytes);await Assert.ThrowsAsync<InvalidDataException>(()=>f.Backend.LaunchInstallerAsync(offer,CancellationToken.None));Assert.Equal(0,f.Launcher.Calls);}
 [Fact]public async Task SuccessfulHandoffConsumesOfferExactlyOnce(){using var f=new Fixture();var offer=(await f.Backend.CheckAsync(CancellationToken.None))!;await f.Backend.DownloadAndValidateAsync(offer,null,CancellationToken.None);Assert.Equal(InstallerHandoffResult.Started,await f.Backend.LaunchInstallerAsync(offer,CancellationToken.None));await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Backend.LaunchInstallerAsync(offer,CancellationToken.None));Assert.Equal(1,f.Launcher.Calls);}
 [Fact]public async Task RecheckingInvalidatesPreviousCheckedReceipt(){using var f=new Fixture();var old=(await f.Backend.CheckAsync(CancellationToken.None))!;var fresh=await f.Backend.CheckAsync(CancellationToken.None);Assert.NotEqual(old!.Token,fresh!.Token);await Assert.ThrowsAsync<InvalidOperationException>(()=>f.Backend.DownloadAndValidateAsync(old,null,CancellationToken.None));Assert.Equal(0,f.Http.Downloads);}
 [Fact]public async Task CancelledHandoffCanRetryTheSameVerifiedOffer(){using var f=new Fixture();var offer=(await f.Backend.CheckAsync(CancellationToken.None))!;await f.Backend.DownloadAndValidateAsync(offer,null,CancellationToken.None);f.Launcher.Result=InstallerHandoffResult.Cancelled;Assert.Equal(InstallerHandoffResult.Cancelled,await f.Backend.LaunchInstallerAsync(offer,CancellationToken.None));f.Launcher.Result=InstallerHandoffResult.Started;Assert.Equal(InstallerHandoffResult.Started,await f.Backend.LaunchInstallerAsync(offer,CancellationToken.None));Assert.Equal(2,f.Launcher.Calls);}
 [Fact]public async Task CancelledDownloadNeverAcquiresOrLaunches(){using var f=new Fixture();var offer=(await f.Backend.CheckAsync(CancellationToken.None))!;using var cancel=new CancellationTokenSource();cancel.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>f.Backend.DownloadAndValidateAsync(offer,null,cancel.Token));Assert.Equal(0,f.Http.Downloads);Assert.Equal(0,f.Launcher.Calls);Assert.False(System.IO.Directory.Exists(f.Directory));}
 [Fact]public async Task MissingReleaseIsCheckFailureNotNoNewerVersion(){using var f=new Fixture();f.Http.MissingRelease=true;using var model=new OwnUpdateController(new(f.Backend,Policy,()=>true));await model.CheckAsync();Assert.True(model.CheckFailed);Assert.Null(model.Offer);Assert.DoesNotContain("No newer",model.Message);Assert.Equal(0,f.Http.Downloads);}
}
