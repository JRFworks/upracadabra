using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;
namespace Upracadabra.Tests;
public class InstallationFactsTests
{
    private static InstalledApp App => new("a", "Name", "Publisher", "1.0", null, "machine", "", ["fixture"]) { ProductCode = "{11111111-1111-1111-1111-111111111111}" };
    private static ReleaseMetadata Release => new(ManifestResolver.PublicSourceId, "Example.App", "1.0", "", "unknown", "unknown", null);
    private const string Manifest = "PackageIdentifier: Example.App\nPackageVersion: '1.0'\nScope: machine\nInstallerType: wix\nInstallers:\n- Architecture: x64\n  ProductCode: '{11111111-1111-1111-1111-111111111111}'\nManifestType: installer\n";
    [Fact] public void ExactCodeProducesArchitectureScopeAndType() { var facts = ManifestResolver.FindInstallationFacts(Release, App, Manifest); Assert.Equal("x64", facts?.Architecture); Assert.Equal("machine", facts?.Scope); Assert.Equal("wix", facts?.InstallerType); }
    [Fact] public void SameCodeAcrossArchitecturesRemainsUnknown() { Assert.Null(ManifestResolver.FindInstallationFacts(Release, App, Manifest.Replace("ManifestType:", "- Architecture: x86\n  ProductCode: '{11111111-1111-1111-1111-111111111111}'\nManifestType:"))); }
    [Fact] public void DisplayNameIsNotArchitectureEvidence() { Assert.Null(ManifestResolver.FindInstallationFacts(Release, App with { ProductCode = "other" }, Manifest)); }
    [Fact] public void DifferentVersionOrScopeCannotEstablishFacts() { Assert.Null(ManifestResolver.FindInstallationFacts(Release with { Version = "2.0" }, App, Manifest)); Assert.Null(ManifestResolver.FindInstallationFacts(Release, App with { Scope = "user" }, Manifest)); }
}
