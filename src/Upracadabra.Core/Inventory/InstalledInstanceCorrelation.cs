namespace Upracadabra.Core.Inventory;

public sealed record InstalledInstanceCorrelation(string Kind, string OwnerRoot, string MetadataRoot, string Version,
    string OfficeHubFullName, string LegacyFullName, string ManifestSha256,
    string MainSha256, string ProxySha256, string UninstallerSha256)
{
    public bool IsBounded => Kind == "copilot-migration-v1"
        && new[] { OwnerRoot, MetadataRoot, Version, OfficeHubFullName, LegacyFullName }.All(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 512)
        && new[] { ManifestSha256, MainSha256, ProxySha256, UninstallerSha256 }
            .All(x => x is { Length: 64 } && x.All(Uri.IsHexDigit));
}
