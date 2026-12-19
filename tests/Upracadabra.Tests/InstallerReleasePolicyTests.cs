using System.Text.Json;
using Upracadabra.Core.Updates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class InstallerReleasePolicyTests
{
 private static SelfUpdatePolicy Policy=>new("JRF.Upracadabra","win-x64-stable","x64","0.1.11",OwnReleaseSources.PublicRepository);
 private static InstallerReleaseManifest Manifest=>new(1,"JRF.Upracadabra","0.1.12","win-x64-stable","x64",InstallerReleaseManifest.AssetName("0.1.12"),100,new string('A',64));
 [Fact]public void ExactNewStableInstallerIsAccepted(){Manifest.Validate(Policy,"v0.1.12");Assert.Equal(Manifest,InstallerReleaseManifest.Parse(JsonSerializer.SerializeToUtf8Bytes(Manifest),Policy,"v0.1.12"));}
 [Theory][InlineData("package")][InlineData("channel")][InlineData("architecture")][InlineData("version")][InlineData("tag")][InlineData("name")][InlineData("size")][InlineData("hash")][InlineData("schema")]
 public void MismatchedReleaseNeverAuthorizesInstaller(string kind)
 {var m=kind switch{"package"=>Manifest with{PackageId="Other.App"},"channel"=>Manifest with{Channel="beta"},"architecture"=>Manifest with{Architecture="arm64"},"version"=>Manifest with{Version="0.1.11"},"name"=>Manifest with{FileName="../setup.exe"},"size"=>Manifest with{Size=300_000_000},"hash"=>Manifest with{Sha256="bad"},"schema"=>Manifest with{SchemaVersion=2},_=>Manifest};Assert.Throws<InvalidDataException>(()=>m.Validate(Policy,kind=="tag"?"v0.1.13":"v0.1.12"));}
 [Theory][InlineData("{not-json}")][InlineData("{}")][InlineData("[]")]
 public void InvalidJsonHasUsefulFailure(string json)=>Assert.Throws<InvalidDataException>(()=>InstallerReleaseManifest.Parse(System.Text.Encoding.UTF8.GetBytes(json),Policy,"v0.1.12"));
}
