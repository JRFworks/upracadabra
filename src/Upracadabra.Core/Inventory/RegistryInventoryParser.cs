namespace Upracadabra.Core.Inventory;
public sealed record RegistryRecord(string Key, string Name, string? Version, string Publisher, string Scope, string View, bool SystemComponent,
    string? InstallLocation = null);
public static class RegistryInventoryParser
{
    public static InstalledApp? Parse(RegistryRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.Name) || record.SystemComponent) return null;
        var code = Guid.TryParse(record.Key, out var guid) ? guid.ToString("B").ToUpperInvariant() : null;
        var identity = code is not null ? $"product:{code}:{record.Scope}" : $"registry:{record.Scope}:{record.View}:{record.Key}";
        return new(identity, record.Name, record.Publisher, record.Version, null, record.Scope, null,
            [$"Uninstall registry ({record.Scope}, {record.View}-bit view)"]) { ProductCode = code,
                IdentityEvidence = new InstalledIdentityEvidence("registry", record.Key, record.Name, record.Publisher, record.Version, record.Scope, record.View,
                    PayloadRoot: record.InstallLocation) is var witness && witness.IsBounded ? [witness] : [],
                IdentityEvidenceIncomplete = record.Key.Length > 512 || record.Name.Length > 512 || record.Publisher.Length > 512
                    || record.Version?.Length > 512 || record.InstallLocation?.Length > 512 };
    }

}
