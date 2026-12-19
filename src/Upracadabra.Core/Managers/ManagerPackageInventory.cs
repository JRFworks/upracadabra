using Upracadabra.Core.AppUpdates;
namespace Upracadabra.Core.Managers;
// Package bookkeeping, never an installed-product row, ownership proof or latest feed.
public sealed record ManagerPackageObservation(string ManagerId,string PackageId,string PackageVersion,string Scope,DateTimeOffset ObservedAt)
{
    public string Provenance=>"Local manager package bookkeeping";
    public string? SourceId=>null;
    public string? InstalledProductVersion=>null;
    public string? LatestVersion=>null;
    public UpdateOwnershipState Ownership=>UpdateOwnershipState.Unknown;
}
public sealed class ManagerPackageInventory
{
    public ManagerPackageInventory(IEnumerable<ManagerPackageObservation> packages,IEnumerable<string> warnings,bool rootFound,DateTimeOffset observedAt)
    {Packages=Array.AsReadOnly(packages.Take(2049).ToArray());CoverageWarnings=Array.AsReadOnly(warnings.Take(2049).ToArray());if(Packages.Count>2048||CoverageWarnings.Count>2048)throw new ArgumentException("Manager inventory budget exceeded.");RootFound=rootFound;ObservedAt=observedAt;}
    public IReadOnlyList<ManagerPackageObservation> Packages{get;}
    public IReadOnlyList<string> CoverageWarnings{get;}
    public bool RootFound{get;}
    public DateTimeOffset ObservedAt{get;}
    public bool CompleteWithinRoot=>RootFound&&CoverageWarnings.Count==0;
}
public interface IManagerPackageInventoryReader
{Task<ManagerPackageInventory> ReadAsync(CancellationToken cancellationToken);}
