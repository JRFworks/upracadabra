using Upracadabra.Core.Catalog;
namespace Upracadabra.Core.AppUpdates;
public sealed record MsiUpgradeIdentity(string ProductCode,string UpgradeCode,string Name,string Publisher,string Version,string Architecture,string Scope);
public sealed record NativeSuccessorObservation(string SourceId,string PackageId,string ProductCode,FreshInstalledUpdateFacts Facts,MsiUpgradeIdentity? MsiIdentity,int ExactLocalMatches,int RelatedInstalledProducts,bool OriginalRegistrationPresent,bool SearchTruncated,VersionRelation ComparedToTarget,VersionRelation ComparedToPrior);
public static class NativeSuccessorPolicy
{
 public static bool Verify(AppRow reviewed,MsiUpgradeIdentity? before,NativeSuccessorObservation after)
 {
  var current=after.MsiIdentity;var facts=after.Facts;var original=reviewed.Installed;var target=reviewed.Catalog.Latest;
  static bool Same(string? a,string? b)=>!string.IsNullOrWhiteSpace(a)&&string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
  return before is not null&&current is not null&&target is not null
   &&after.SourceId==ManifestResolver.PublicSourceId&&after.SourceId==target.SourceId&&after.PackageId==target.PackageId
   &&after.ExactLocalMatches==1&&after.RelatedInstalledProducts==1&&!after.OriginalRegistrationPresent&&!after.SearchTruncated
   &&after.ComparedToTarget is VersionRelation.Equal or VersionRelation.Greater&&after.ComparedToPrior==VersionRelation.Greater
   &&facts.IdentifiersMatch&&facts.Channel==original.Channel&&facts.Channel==target.Channel&&facts.Scope==original.Scope
   &&Same(before.ProductCode,original.ProductCode)&&!Same(before.ProductCode,current.ProductCode)&&Same(after.ProductCode,current.ProductCode)
   &&Guid.TryParse(before.ProductCode,out _)&&Guid.TryParse(current.ProductCode,out _)
   &&Guid.TryParse(before.UpgradeCode,out _)&&Same(before.UpgradeCode,current.UpgradeCode)
   &&(Same(before.Name,current.Name) || target.PackageId == "Oracle.VirtualBox"
       && DesktopUpgrade.SameVirtualBox(before,original) && current.Name == $"Oracle VirtualBox {current.Version}"
       && Providers.DesktopReleases.Comparable(target.PackageId,current.Version,before.Version))
   &&Same(before.Publisher,current.Publisher)
   &&before.Version==original.InstalledVersion&&current.Version==facts.Version
   &&before.Scope==original.Scope&&current.Scope==before.Scope
   &&before.Architecture is "x86" or "x64" or "arm64"&&current.Architecture==before.Architecture
   &&(original.Architecture is null||original.Architecture==current.Architecture)
   &&AppUpdateGuards.InstallerTypesCompatible(original.InstallerType??"unknown","msi")
   &&AppUpdateGuards.InstallerTypesCompatible(facts.InstallerType,"msi")
   &&NativeUpdatePolicy.VerifyUpdatedInstallation(reviewed,facts with{IdentifiersMatch=true},after.ComparedToTarget);
 }
}
