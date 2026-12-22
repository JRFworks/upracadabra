using Upracadabra.Core.Catalog;
namespace Upracadabra.Core.AppUpdates;
public sealed record MsiUpgradeIdentity(string ProductCode,string UpgradeCode,string Name,string Publisher,string Version,string Architecture,string Scope);
public sealed record NativeSuccessorObservation(string SourceId,string PackageId,string ProductCode,FreshInstalledUpdateFacts Facts,MsiUpgradeIdentity? MsiIdentity,int ExactLocalMatches,int RelatedInstalledProducts,bool OriginalRegistrationPresent,bool SearchTruncated,VersionRelation ComparedToTarget,VersionRelation ComparedToPrior);
// Keep the evidence that linked a changed ProductCode to the reviewed copy.
// Recheck it after transport before replacing the old display record.
public sealed record MsiReplacement(MsiUpgradeIdentity Before, NativeSuccessorObservation After)
{
    public Inventory.InstalledApp? Project(AppRow reviewed)
    {
        if (Before is null || After is not { Facts: not null, MsiIdentity: { } current }
            || reviewed.Installed.PackageFamilyName is not null || reviewed.Installed.InstanceCorrelation is not null
            || !NativeSuccessorPolicy.Verify(reviewed, Before, After)
            || string.IsNullOrWhiteSpace(current.Name) || current.Name.Length > 512 || current.Name.Any(char.IsControl)
            || string.IsNullOrWhiteSpace(current.Publisher) || current.Publisher.Length > 512 || current.Publisher.Any(char.IsControl))
            return null;
        var code = Guid.Parse(current.ProductCode).ToString("B").ToUpperInvariant();
        // No old registry keys or installer selection may follow a replacement.
        return new($"product:{code}:{current.Scope}", current.Name, current.Publisher, current.Version,
            current.Architecture, current.Scope, After.Facts.Channel, ["Windows Installer"])
            { ProductCode = code, InstallerType = After.Facts.InstallerType, ObservedVersions = [current.Version] };
    }
}

public static class NativeSuccessorPolicy
{
 public static bool Verify(AppRow reviewed,MsiUpgradeIdentity? before,NativeSuccessorObservation after)
 {
  var current=after.MsiIdentity;var facts=after.Facts;var original=reviewed.Installed;var target=reviewed.Catalog.Latest;
  static bool Same(string? a,string? b)=>!string.IsNullOrWhiteSpace(a)&&string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
  return before is not null&&current is not null&&target is not null&&facts is not null
   &&after.SourceId==ManifestResolver.PublicSourceId&&after.SourceId==target.SourceId&&after.PackageId==target.PackageId
   &&after.ExactLocalMatches==1&&after.RelatedInstalledProducts==1&&!after.OriginalRegistrationPresent&&!after.SearchTruncated
   &&after.ComparedToTarget is VersionRelation.Equal or VersionRelation.Greater&&after.ComparedToPrior==VersionRelation.Greater
   &&facts.IdentifiersMatch&&facts.Channel==original.Channel&&facts.Channel==target.Channel&&facts.Scope==original.Scope
   &&Same(before.ProductCode,original.ProductCode)&&Same(after.ProductCode,current.ProductCode)
   &&Guid.TryParse(before.ProductCode,out var oldId)&&oldId!=Guid.Empty
   &&Guid.TryParse(current.ProductCode,out var newId)&&newId!=Guid.Empty&&oldId!=newId
   &&Guid.TryParse(before.UpgradeCode,out var family)&&family!=Guid.Empty&&family!=oldId&&family!=newId
   &&Same(before.UpgradeCode,current.UpgradeCode)
   &&(Same(before.Name,current.Name) || target.PackageId == "Oracle.VirtualBox"
       && DesktopUpgrade.SameVirtualBox(before,original) && current.Name == $"Oracle VirtualBox {current.Version}"
       && Providers.DesktopReleases.Comparable(target.PackageId,current.Version,before.Version))
   &&Same(before.Publisher,current.Publisher)
   &&before.Version==original.InstalledVersion&&current.Version==facts.Version
   &&before.Scope==original.Scope&&current.Scope==before.Scope
   &&before.Architecture is "x86" or "x64" or "arm64"&&current.Architecture==before.Architecture
   &&(original.Architecture is null||original.Architecture==current.Architecture)
   &&(facts.Architecture=="unknown"||facts.Architecture==current.Architecture)
   &&AppUpdateGuards.InstallerTypesCompatible(original.InstallerType??"unknown","msi")
   &&AppUpdateGuards.InstallerTypesCompatible(facts.InstallerType,"msi")
   &&NativeUpdatePolicy.VerifyUpdatedInstallation(reviewed,facts with{IdentifiersMatch=true},after.ComparedToTarget);
 }
}
