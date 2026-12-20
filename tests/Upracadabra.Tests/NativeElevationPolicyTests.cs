using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public sealed class NativeElevationPolicyTests
{
 [Theory]
 [InlineData("elevationRequired",true)]
 [InlineData("elevatesSelf",false)]
 [InlineData("elevationProhibited",false)]
 public void StoreRouteDistinguishesRequiredCallerFromInstallerPrompt(string requirement,bool outside)
 {
     var r=Review();
     Assert.Equal(outside,NativeElevationPolicy.NeedsExternalUpdate(r.Row.Installed,r.Row.Catalog.Latest!,Manifest("runFullTrust",requirement:requirement)));
 }
 [Fact] public void StoreRouteRequiresExternalServicingForBoundServices()
 {
     var r=Review();
     Assert.True(NativeElevationPolicy.NeedsExternalUpdate(r.Row.Installed,r.Row.Catalog.Latest!,Manifest()));
     Assert.True(NativeElevationPolicy.NeedsWindowsServicing(r.Row.Catalog.Latest! with { PackageId="Microsoft.WSL" }));
     Assert.False(NativeElevationPolicy.NeedsWindowsServicing(r.Row.Catalog.Latest! with { PackageId="Microsoft.WSL",SourceId="untrusted" }));
 }
 [Fact]
 public void AmbiguousVariantsCannotGrantAnElevatedReviewOrStartFromStore()
 {
     var review = Review();
     var release = review.Row.Catalog.Latest!;
     var mixed = Manifest() + Manifest("runFullTrust").Split("Installers:\n")[1];
     Assert.False(NativeElevationPolicy.RequiresAdministrator(review.Row.Installed, release, mixed));
     Assert.True(NativeElevationPolicy.NeedsExternalUpdate(review.Row.Installed, release, mixed));
 }
 private static string Manifest(string caps="packagedServices",string family="Fixture_family",string version="2.0",string architecture="x64",string requirement="")=>$"PackageIdentifier: Fixture.A\nPackageVersion: {version}\nManifestType: installer\nInstallers:\n- Architecture: {architecture}\n  InstallerType: msix\n  PackageFamilyName: {family}\n  ElevationRequirement: {requirement}\n  RestrictedCapabilities:\n  - {caps}\n";
 private static AppUpdateReview Review()=>BatchElevationTests.Review()with{Row=BatchElevationTests.Review().Row with{Installed=BatchElevationTests.Review().Row.Installed with{ProductCode=null,InstallerType="msix",PackageFamilyName="Fixture_family"}}};
 [Theory][InlineData("packagedServices")][InlineData("localSystemServices")]public void BoundMsixServiceRequestsElevation(string capability){var r=Review();Assert.True(NativeElevationPolicy.RequiresAdministrator(r.Row.Installed,r.Row.Catalog.Latest!,Manifest(capability)));}
 [Theory][InlineData("other-family","2.0","x64")][InlineData("Fixture_family","3.0","x64")][InlineData("Fixture_family","2.0","arm64")]public void UnboundVariantCannotDemandPrivilege(string family,string version,string arch){var r=Review();Assert.False(NativeElevationPolicy.RequiresAdministrator(r.Row.Installed,r.Row.Catalog.Latest!,Manifest(family:family,version:version,architecture:arch)));}
 [Fact]public void OrdinaryOrElevationProhibitedInstallerStaysUnelevated(){var r=Review();Assert.False(NativeElevationPolicy.RequiresAdministrator(r.Row.Installed,r.Row.Catalog.Latest!,Manifest("runFullTrust")));Assert.False(NativeElevationPolicy.RequiresAdministrator(r.Row.Installed,r.Row.Catalog.Latest!,Manifest(requirement:"elevationProhibited")));}
 [Fact]public void DeclaredElevationRequirementUsesTheSameBoundVariant(){var r=Review();Assert.True(NativeElevationPolicy.RequiresAdministrator(r.Row.Installed,r.Row.Catalog.Latest!,Manifest("runFullTrust",requirement:"elevationRequired")));}
 [Fact]public void ElevationNeedParticipatesInConsent(){var r=Review();Assert.NotEqual(r.Fingerprint,(r with{RequiresAdministratorApproval=true}).Fingerprint);}
}
