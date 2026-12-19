using System.Text.Json;
namespace Upracadabra.Core.Updates;
public sealed record InstallerReleaseManifest(int SchemaVersion,string PackageId,string Version,string Channel,string Architecture,string FileName,long Size,string Sha256)
{
 public static string AssetName(string version)=>$"Upracadabra-Setup-{version}-win-x64-stable.exe";
 public static InstallerReleaseManifest Parse(ReadOnlySpan<byte> json,SelfUpdatePolicy policy,string tag)
 {
  try
  {
   if(json.Length>32768)throw new InvalidDataException("Installer manifest is too large.");
   using var document=JsonDocument.Parse(json.ToArray(),new JsonDocumentOptions{MaxDepth=8});
   if(document.RootElement.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("Installer manifest must be an object.");
   var names=document.RootElement.EnumerateObject().Select(x=>x.Name).ToArray();
   if(names.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=names.Length)throw new InvalidDataException("Duplicate manifest fields are not allowed.");
   var manifest=JsonSerializer.Deserialize<InstallerReleaseManifest>(json,new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new InvalidDataException("Installer manifest is missing.");
   manifest.Validate(policy,tag);return manifest;
  }
  catch(JsonException error){throw new InvalidDataException("Installer manifest is invalid.",error);}
 }
 public void Validate(SelfUpdatePolicy policy,string tag)
 {
  if(SchemaVersion!=1||PackageId!=policy.PackageId||Channel!=policy.Channel||Architecture!=policy.Architecture||tag!="v"+Version
   ||FileName!=AssetName(Version)||Size<1||Size>268435456||Sha256 is null||!System.Text.RegularExpressions.Regex.IsMatch(Sha256,"^[A-Fa-f0-9]{64}$"))
   throw new InvalidDataException("Installer identity, channel, architecture, asset, size or checksum does not match.");
  policy.Validate(new(Guid.Empty,PackageId,Version,Channel,Architecture,policy.FeedDirectory));
 }
}
public enum InstallerSignatureState{Unsigned,TrustedSigned}
public enum InstallerHandoffResult{Started,Cancelled}
public interface IInstallerFileVerifier{Task<InstallerSignatureState> VerifyAsync(string path,InstallerReleaseManifest release,CancellationToken ct);}
public interface IInstallerLauncher{Task<InstallerHandoffResult> LaunchAsync(string path,CancellationToken ct);}
