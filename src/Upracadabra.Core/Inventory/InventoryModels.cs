namespace Upracadabra.Core.Inventory;

public sealed record InstalledApp(string Identity, string Name, string Publisher, string? InstalledVersion,
    string? Architecture, string? Scope, string? Channel, IReadOnlyList<string> Origins)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Upracadabra.Core.AppUpdates.FirefoxInstallationProof? FirefoxInstallation { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public Upracadabra.Core.Providers.FirefoxReleaseEvidence? FirefoxRelease { get; init; }
    private IReadOnlyList<InstalledIdentityEvidence> identityEvidence = Array.Empty<InstalledIdentityEvidence>();
    public IReadOnlyList<InstalledIdentityEvidence> IdentityEvidence
    {
        get => identityEvidence;
        init => identityEvidence = InstalledIdentityEvidence.Copy(value);
    }
    public bool IdentityEvidenceIncomplete { get; init; }
    public bool HasConflictingKnownChannels => ObservedChannels.Concat(Channel is null ? [] : [Channel])
        .Distinct(StringComparer.Ordinal).Take(2).Count() > 1;
    // A narrowly verified physical-owner relation. Leaf witnesses retain their own
    // scope and native target; this does not turn a user package into machine ARP.
    public InstalledInstanceCorrelation? InstanceCorrelation { get; init; }
    private IReadOnlyList<string> observedChannels = Array.Empty<string>();
    public IReadOnlyList<string> ObservedChannels
    {
        get => observedChannels;
        init => observedChannels = InstalledIdentityEvidence.CopyChannels(value);
    }
    public string? ProductCode { get; init; }
    public string? PackageFamilyName { get; init; }
    public string? CatalogPackageId { get; init; }
    public string? InstallerType { get; init; }
    public bool ConflictingVersions { get; init; }
    public IReadOnlyList<string?> ObservedVersions { get; init; } = [];

    // A registry lookup may use the raw key of a shared HKCU registration.
    // Neither witness is discarded from the identity or the action binding.
    internal static bool AreUserMirrors(InstalledIdentityEvidence first, InstalledIdentityEvidence second) =>
        first is { Kind: "registry", Scope: "user", View: "32" or "64" }
        && second.View == (first.View == "32" ? "64" : "32")
        && first == (second with { View = first.View });

    internal InstalledIdentityEvidence? UniqueRegistration()
    {
        var entries = IdentityEvidence.Where(w => w.Kind == "registry").ToArray();
        return entries switch
        {
            [var single] => single,
            [var a, var b] when Scope == "user" && AreUserMirrors(a, b) => a,
            _ => null
        };
    }
}

public sealed record InventorySnapshot(IReadOnlyList<InstalledApp> Apps, IReadOnlyList<string> CoverageWarnings, DateTimeOffset ObservedAt)
{
    public int? SourceRecordCount { get; init; }
    public bool Complete => CoverageWarnings.Count == 0;
}

public interface IInventoryReader { Task<InventorySnapshot> ReadAsync(CancellationToken cancellationToken); }
public interface IInventorySource { Task<InventorySnapshot> ReadAsync(CancellationToken cancellationToken); }
