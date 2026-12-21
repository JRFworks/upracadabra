using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Security.Cryptography;
using Upracadabra.Core.Updates;
namespace Upracadabra.App.Updates;
public sealed class GitHubInstallerUpdateBackend(SelfUpdatePolicy policy,HttpClient client,string cacheDirectory,IInstallerFileVerifier verifier,IInstallerLauncher launcher):ISelfUpdateBackend
{
 public const string ManifestName="upracadabra-win-x64-stable.json";
 private readonly SemaphoreSlim gate=new(1,1);
 private const string LatestEndpoint = "https://api.github.com/repos/JRFworks/upracadabra/releases/latest";
 private const string FirstReleaseEndpoint = "https://api.github.com/repos/JRFworks/upracadabra/releases?per_page=1";
 public string? PublishedVersion { get; private set; }
 private Receipt? receipt;
 private sealed record Receipt(SelfUpdateOffer Offer,InstallerReleaseManifest Manifest,Uri AssetUri);
 private async Task Enter(CancellationToken ct){if(!await gate.WaitAsync(0,ct))throw new InvalidOperationException("Another own-update operation is still active.");}
 public async Task<SelfUpdateOffer?> CheckAsync(CancellationToken ct)
 {
  await Enter(ct);
  try
  {
   PublishedVersion=null;
   receipt=null;if(!OwnReleaseSources.IsPublicRepository(policy.FeedDirectory))throw new InvalidDataException("Only the approved public release repository is supported.");
   using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,timeout.Token);
   using var response=await GetAsync(new(LatestEndpoint),true,linked.Token);
   if (response.StatusCode == HttpStatusCode.NotFound)
   {
    // GitHub returns 404 for both an empty feed and an inaccessible repository.
    using var list = await GetAsync(new(FirstReleaseEndpoint), true, linked.Token);
    if (list.StatusCode == HttpStatusCode.OK)
    {
     using var page = JsonDocument.Parse(await ReadBounded(list, 524288, linked.Token), new JsonDocumentOptions { MaxDepth=16 });
     if (page.RootElement.ValueKind == JsonValueKind.Array && page.RootElement.GetArrayLength() == 0) return null;
    }
    throw new InvalidDataException("The stable release could not be confirmed.");
   }
   response.EnsureSuccessStatusCode();var json=await ReadBounded(response,524288,linked.Token);
   using var release=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=16});var root=release.RootElement;
   if(root.GetProperty("draft").GetBoolean()||root.GetProperty("prerelease").GetBoolean())return null;
   var tag=root.GetProperty("tag_name").GetString()??"";var version=tag.StartsWith("v",StringComparison.Ordinal)?tag[1..]:"";
   if (!Version.TryParse(version, out var next) || next.Build < 0 || next.Revision >= 0 || next.ToString(3) != version ||
       next.Major > ushort.MaxValue || next.Minor > ushort.MaxValue || next.Build > ushort.MaxValue ||
       !Version.TryParse(policy.CurrentVersion, out var current)) throw new InvalidDataException("Release version is invalid.");
   if (next <= current) { PublishedVersion = version; return null; }
   policy.Validate(new(Guid.Empty,policy.PackageId,version,policy.Channel,policy.Architecture,policy.FeedDirectory));
   var assets=root.GetProperty("assets").EnumerateArray().ToArray();
   Uri Asset(string name)
   {
    var matches=assets.Where(x=>x.GetProperty("name").GetString()==name).ToArray();
    if(matches.Length!=1)throw new InvalidDataException("The exact installer release asset is missing or duplicated.");
    var value=matches[0].GetProperty("browser_download_url").GetString();
    var expected="https://github.com/JRFworks/upracadabra/releases/download/"+tag+"/"+name;
    if(value!=expected||!Uri.TryCreate(value,UriKind.Absolute,out var uri))throw new InvalidDataException("Release asset is outside the approved repository/version.");
    return uri;
   }
   using var manifestResponse=await GetAsync(Asset(ManifestName),false,linked.Token);manifestResponse.EnsureSuccessStatusCode();
   var manifest=InstallerReleaseManifest.Parse(await ReadBounded(manifestResponse,32768,linked.Token),policy,tag);
   var assetUri=Asset(manifest.FileName);var asset=assets.Single(x=>x.GetProperty("name").GetString()==manifest.FileName);
   if(asset.GetProperty("size").GetInt64()!=manifest.Size)throw new InvalidDataException("Manifest and installer asset size differ.");
   var notes=root.TryGetProperty("body",out var body)?body.GetString()??"":"";
   var offer=new SelfUpdateOffer(Guid.NewGuid(),manifest.PackageId,manifest.Version,manifest.Channel,manifest.Architecture,policy.FeedDirectory){ReleaseNotes=notes[..Math.Min(2000,notes.Length)]};
   receipt=new(offer,manifest,assetUri);PublishedVersion=version;return offer;
  }
  catch(Exception error)when(error is JsonException or KeyNotFoundException or InvalidOperationException){throw new InvalidDataException("The release metadata is invalid or incomplete.",error);}
  finally{gate.Release();}
 }
 public async Task DownloadAndValidateAsync(SelfUpdateOffer offer,IProgress<int>? progress,CancellationToken ct)
 {
  await Enter(ct);string? partial=null;
  try
  {
   var selected=Resolve(offer);EnsureCache();var final=Path.Combine(Path.GetFullPath(cacheDirectory),selected.Manifest.FileName);
   partial=final+"."+Guid.NewGuid().ToString("N")+".part";
   using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(5));using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,timeout.Token);
   using var response=await GetAsync(selected.AssetUri,false,linked.Token);response.EnsureSuccessStatusCode();
   if(response.Content.Headers.ContentLength is { } length&&length!=selected.Manifest.Size)throw new InvalidDataException("Installer download size differs.");
   await using(var source=await response.Content.ReadAsStreamAsync(linked.Token))
   await using(var target=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
   {
    var buffer=new byte[65536];long total=0;int read;
    while((read=await source.ReadAsync(buffer,linked.Token))>0){total+=read;if(total>selected.Manifest.Size)throw new InvalidDataException("Installer download exceeded its confirmed size.");await target.WriteAsync(buffer.AsMemory(0,read),linked.Token);progress?.Report((int)(total*100/selected.Manifest.Size));}
    if(total!=selected.Manifest.Size)throw new InvalidDataException("Installer download is incomplete.");
   }
   await ValidateFile(partial,selected.Manifest,linked.Token);ct.ThrowIfCancellationRequested();File.Move(partial,final,true);partial=null;
  }
  finally{if(partial is not null&&File.Exists(partial))File.Delete(partial);gate.Release();}
 }
 public async Task<InstallerHandoffResult> LaunchInstallerAsync(SelfUpdateOffer offer,CancellationToken ct)
 {
  await Enter(ct);
  try
  {
   var selected=Resolve(offer);EnsureCache(false);var path=Path.Combine(Path.GetFullPath(cacheDirectory),selected.Manifest.FileName);
   await using var hold=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
   await ValidateFile(path,selected.Manifest,ct);ct.ThrowIfCancellationRequested();
   var result=await launcher.LaunchAsync(path,ct);if(result==InstallerHandoffResult.Started)receipt=null;return result;
  }
  finally{gate.Release();}
 }
 private Receipt Resolve(SelfUpdateOffer offer)
 {policy.Validate(offer);return receipt is { } selected&&selected.Offer==offer?selected:throw new InvalidOperationException("Check this exact release before downloading or installing it.");}
 private async Task ValidateFile(string path,InstallerReleaseManifest manifest,CancellationToken ct)
 {
  if(new FileInfo(path).Length!=manifest.Size)throw new InvalidDataException("Installer file size changed.");
  await using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
  var hash=Convert.ToHexString(await SHA256.HashDataAsync(file,ct));if(!hash.Equals(manifest.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Installer checksum failed; nothing was launched.");
  if(await verifier.VerifyAsync(path,manifest,ct)!=InstallerSignatureState.TrustedSigned)
   throw new InvalidDataException("This installer has no trusted signature. Nothing was launched.");
 }
 private void EnsureCache(bool create=true)
 {
  if(!Path.IsPathFullyQualified(cacheDirectory)||cacheDirectory.StartsWith(@"\\"))throw new InvalidDataException("A local own-update cache is required.");
  for(var directory=new DirectoryInfo(Path.GetFullPath(cacheDirectory));directory is not null;directory=directory.Parent)
   if(directory.Exists&&(directory.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Own-update cache cannot be redirected through a filesystem link.");
  if(create)Directory.CreateDirectory(cacheDirectory);
 }
 private async Task<HttpResponseMessage> GetAsync(Uri uri,bool api,CancellationToken ct)
 {
  for(var redirects=0;redirects<5;redirects++)
  {
   ValidateUri(uri,api);using var request=new HttpRequestMessage(HttpMethod.Get,uri);request.Headers.UserAgent.ParseAdd("Upracadabra");
   var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
   if(response.RequestMessage?.RequestUri is { } actual)
   {
    try { ValidateUri(actual,api); if (api && actual != uri) throw new InvalidDataException("Unexpected GitHub API route."); }
    catch { response.Dispose(); throw; }
   }
   if(response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Redirect or HttpStatusCode.RedirectMethod or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
   {var location=response.Headers.Location;response.Dispose();if(api)throw new InvalidDataException("Unexpected GitHub API redirect.");if(location is null)throw new InvalidDataException("Release redirect is missing.");uri=location.IsAbsoluteUri?location:new Uri(uri,location);continue;}
   return response;
  }
  throw new InvalidDataException("Release download redirected too many times.");
 }
 private static void ValidateUri(Uri uri,bool api)
 {
  if(uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo.Length>0||uri.Fragment.Length>0||
   (api?uri.AbsoluteUri is not (LatestEndpoint or FirstReleaseEndpoint):uri.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com")))
   throw new InvalidDataException("Release connection is outside approved HTTPS endpoints.");
  if(!api&&uri.Host=="github.com"&&(!uri.AbsolutePath.StartsWith("/JRFworks/upracadabra/releases/download/",StringComparison.Ordinal)||uri.Query.Length>0))
   throw new InvalidDataException("Release connection is outside the approved repository.");
 }
 private static async Task<byte[]> ReadBounded(HttpResponseMessage response,int maximum,CancellationToken ct)
 {
  if(response.Content.Headers.ContentLength>maximum)throw new InvalidDataException("Release response is too large.");
  await using var stream=await response.Content.ReadAsStreamAsync(ct);using var buffer=new MemoryStream();var block=new byte[8192];int read;
  while((read=await stream.ReadAsync(block,ct))>0){if(buffer.Length+read>maximum)throw new InvalidDataException("Release response is too large.");buffer.Write(block,0,read);}
  return buffer.ToArray();
 }
}
