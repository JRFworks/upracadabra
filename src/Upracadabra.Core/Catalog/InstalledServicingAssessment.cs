namespace Upracadabra.Core.Catalog;

/// <summary>Read-only ownership/servicing observations; never installation identity or execution authority.</summary>
public sealed record InstalledServicingAssessment(string RuleId, string InstalledFingerprint, string SourceId,
    string PackageId, string OwnerProductCode, string OwnerProvider, string OwnerVersion, string OwnerUpgradeCode,
    string Architecture, DateTimeOffset ObservedAt)
{
    private IReadOnlyList<InstalledServicingComponent> components = Array.Empty<InstalledServicingComponent>();
    public IReadOnlyList<InstalledServicingComponent> Components
    {
        get => components;
        init => components = Array.AsReadOnly(value?.Take(17).ToArray() ?? []);
    }
}

public sealed record InstalledServicingComponent(string Provider, string ProductCode, string ProviderVersion,
    string InstalledVersion, string Name, string Publisher, string Scope, int ProductState, bool OwnerRegistered);
