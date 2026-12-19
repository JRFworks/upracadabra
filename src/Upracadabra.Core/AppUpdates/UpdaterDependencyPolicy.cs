using Upracadabra.Core.Inventory;
namespace Upracadabra.Core.AppUpdates;
public sealed record UpdaterDependencyTarget(string Family,string Name,string Publisher,string Architecture,string Version,string OriginalFingerprint);
public sealed record DependencyRegistration(string UserSid,string Family,string Name,string Publisher,string Architecture,string Version,string FullName,bool Healthy,bool Staged,bool MainPackage);
public static class UpdaterDependencyPolicy
{
 public const string Package="Microsoft.AppInstaller",Family="Microsoft.DesktopAppInstaller_8wekyb3d8bbwe",Name="Microsoft.DesktopAppInstaller",Publisher="CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
 public static bool SupportsActivationWait(string? status,int? hresult,uint? installerCode)=>status=="Ok"&&hresult.GetValueOrDefault()==0&&installerCode.GetValueOrDefault()==0;
 public static bool IsDependency(InstalledApp app,string? source,string? package)=>source==Catalog.ManifestResolver.PublicSourceId && package==Package && string.Equals(app.PackageFamilyName,Family,StringComparison.OrdinalIgnoreCase);
 public static UpdaterDependencyTarget? Bind(InstalledApp app,string? source,string? package,string? version)
 {
  // This reviewed mapping is main identity, not the independently versioned bundle.
  // Additional releases/architectures require a reviewed profile, never generic normalization.
  if(!IsDependency(app,source,package)||version!="1.29.380"||app.Scope!="user"||app.Architecture!="x64"||app.InstallerType!="msix"
   ||app.Channel!=""||app.ProductCode is not null||app.IdentityEvidenceIncomplete||app.ConflictingVersions||app.HasConflictingKnownChannels)return null;
  var independent=app.IdentityEvidence.Where(x=>x.Kind=="msix").ToArray();
  if(independent.Length!=1)return null;var witness=independent[0];
  if(!string.Equals(witness.Key,Family,StringComparison.OrdinalIgnoreCase)||witness.PublisherIdentity!=Publisher||witness.Scope!="user"
   ||witness.Architecture!="x64"||witness.Version!=app.InstalledVersion||witness.FullName!=$"{Name}_{app.InstalledVersion}_x64__8wekyb3d8bbwe")return null;
  return new(Family,Name,Publisher,"x64","1.29.380.0",UpdatePlanningRequest.Fingerprint(app));
 }
 public static bool Activated(UpdaterDependencyTarget target,string userSid,IReadOnlyList<DependencyRegistration> registrations)
 {
  var matches=registrations.Where(x=>string.Equals(x.Family,target.Family,StringComparison.OrdinalIgnoreCase)).ToArray();
  return matches.Length==1&&matches[0] is {} value&&value.UserSid==userSid&&value.Name==target.Name&&value.Publisher==target.Publisher
   &&value.Architecture==target.Architecture&&value.Version==target.Version&&value.Healthy&&!value.Staged&&value.MainPackage
   &&value.FullName==$"{target.Name}_{target.Version}_{target.Architecture}__8wekyb3d8bbwe";
 }
}
