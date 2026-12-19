namespace Upracadabra.Core.Catalog;

public enum VersionRelation { Less, Equal, Greater, Unknown }

public sealed record ReleaseMetadata(string SourceId, string PackageId, string Version,
    string Channel, string Architecture, string InstallerType, Uri? InstallerUri)
{
    public string Scope { get; init; } = "unknown";
    public bool? IsApplicable { get; init; }
    public Uri? OfficialPage { get; init; }
    public DateTimeOffset? SourceUpdatedAt { get; init; }
    public string? Sha256 { get; init; }
}
