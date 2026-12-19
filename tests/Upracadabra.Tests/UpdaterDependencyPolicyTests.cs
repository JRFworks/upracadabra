using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public sealed class UpdaterDependencyPolicyTests
{
 internal static InstalledApp App()=>new("family:appinstaller:user","Anything","Microsoft","1.29.379.0","x64","user","",["synthetic"]){PackageFamilyName=UpdaterDependencyPolicy.Family.ToLowerInvariant(),InstallerType="msix",IdentityEvidence=[new("msix",UpdaterDependencyPolicy.Family,UpdaterDependencyPolicy.Name,"Microsoft","1.29.379.0","user",PublisherIdentity:UpdaterDependencyPolicy.Publisher,FullName:"Microsoft.DesktopAppInstaller_1.29.379.0_x64__8wekyb3d8bbwe",Architecture:"x64")]};
 internal static UpdaterDependencyTarget Target()=>UpdaterDependencyPolicy.Bind(App(),ManifestResolver.PublicSourceId,UpdaterDependencyPolicy.Package,"1.29.380")!;
 internal static DependencyRegistration Registration()=>new("S-1-5-21-fixture",UpdaterDependencyPolicy.Family,UpdaterDependencyPolicy.Name,UpdaterDependencyPolicy.Publisher,"x64","1.29.380.0","Microsoft.DesktopAppInstaller_1.29.380.0_x64__8wekyb3d8bbwe",true,false,true);
 [Fact] public void Exact_identity_maps_native_target_to_main_package_only()
 {Assert.NotNull(Target());Assert.Equal("1.29.380.0",Target().Version);Assert.True(UpdaterDependencyPolicy.IsDependency(App(),ManifestResolver.PublicSourceId,UpdaterDependencyPolicy.Package));Assert.Null(UpdaterDependencyPolicy.Bind(App(),ManifestResolver.PublicSourceId,UpdaterDependencyPolicy.Package,"2026.917.151.0"));}
 [Fact] public void Display_name_never_grants_dependency_identity()
 {Assert.Null(UpdaterDependencyPolicy.Bind(App() with{PackageFamilyName="Other",Name="App Installer"},ManifestResolver.PublicSourceId,UpdaterDependencyPolicy.Package,"1.29.380"));Assert.Null(UpdaterDependencyPolicy.Bind(App(),"other",UpdaterDependencyPolicy.Package,"1.29.380"));Assert.Null(UpdaterDependencyPolicy.Bind(App() with{IdentityEvidence=[]},ManifestResolver.PublicSourceId,UpdaterDependencyPolicy.Package,"1.29.380"));}
 [Fact] public void Exact_active_os_registration_is_only_success()
 {var target=Target();Assert.NotNull(target);var good=Registration();Assert.True(UpdaterDependencyPolicy.Activated(target,good.UserSid,[good]));foreach(var bad in new[]{good with{Version="1.29.379.0"},good with{UserSid="other"},good with{Family="other"},good with{Publisher="other"},good with{Architecture="arm64"},good with{Staged=true},good with{Healthy=false},good with{MainPackage=false},good with{FullName="bundle"}})Assert.False(UpdaterDependencyPolicy.Activated(target,good.UserSid,[bad]));Assert.False(UpdaterDependencyPolicy.Activated(target,good.UserSid,[good,good]));}
}
