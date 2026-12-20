namespace Upracadabra.Core.Inventory;

// Raw witnesses: registry view and branded edition are not installed architecture.
public sealed record InstalledIdentityEvidence(string Kind, string Key, string Name, string Publisher,
    string? Version, string Scope, string? View = null, string? UpgradeCode = null, int? ProductState = null,
    string? PublisherIdentity = null, string? FullName = null, string? Architecture = null,
    string? PayloadRoot = null, string? EntryPoint = null, string? EntryPointOwner = null)
{
    // Local display context only. A saved scan cannot assert a system signature.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool WindowsSystemApp { get; init; }

    public bool IsBounded => Kind is not null && Key is not null && Name is not null && Publisher is not null && Scope is not null
        && new[] { Kind, Key, Name, Publisher, Version, Scope, View, UpgradeCode, PublisherIdentity,
            FullName, Architecture, PayloadRoot, EntryPoint, EntryPointOwner }
        .All(value => value is null || value.Length <= 512) && Kind is "registry" or "msi" or "msix" or "winget-arp" or "winget-msix";
    public static IReadOnlyList<InstalledIdentityEvidence> Copy(IReadOnlyList<InstalledIdentityEvidence> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count > 32) throw new ArgumentOutOfRangeException(nameof(values));
        if (values.Any(x => x is null || !x.IsBounded)) throw new ArgumentException("Invalid identity witness.", nameof(values));
        return Array.AsReadOnly(values.ToArray());
    }
    public static IReadOnlyList<string> CopyChannels(IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count > 32 || values.Any(x => x is null || x.Length > 512)) throw new ArgumentException("Invalid channel witnesses.", nameof(values));
        return Array.AsReadOnly(values.ToArray());
    }
}
