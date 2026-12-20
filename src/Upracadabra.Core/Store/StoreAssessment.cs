namespace Upracadabra.Core.Store;

public enum StoreCheckOutcome { Unsupported, Unknown, Current, UpdateAvailable, Failed }
public enum StoreIdentityKind { MsixFamily, DesktopProduct }
public enum DesktopCatalogIssue { TermsRequired, AccessDenied, Source, Connection, Search, Truncated, Metadata }

// A source opinion is separate from a release reference and is never install authority.
public sealed record StoreAssessment(StoreCheckOutcome Outcome, string RuleId, string CliVersion,
    string InstalledFingerprint, StoreIdentityKind IdentityKind, string QueryIdentity,
    string RegistrationIdentity, string InstalledVersion, string Scope, string Architecture,
    DateTimeOffset CheckedAt, string Reason)
{
    public bool FromPendingList { get; init; }
    public bool IsCached { get; init; }
    // Only a timeout observed in this run can trigger a second lookup.
    [System.Text.Json.Serialization.JsonIgnore]
    public bool TimedOut { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DesktopCatalogIssue? DesktopIssue { get; init; }
    public string? CatalogSourceId { get; init; }
    public Uri? ProductPage { get; init; }
    public string? OfferedVersion { get; init; }
    public bool IsBounded => Enum.IsDefined(Outcome) && Enum.IsDefined(IdentityKind)
        && (DesktopIssue is not { } issue || Enum.IsDefined(issue) && IdentityKind == StoreIdentityKind.DesktopProduct
            && Outcome == StoreCheckOutcome.Failed)
        && Text(RuleId, 80) && Text(CliVersion, 40) && Text(InstalledFingerprint, 128)
        && Text(QueryIdentity, 200) && Text(RegistrationIdentity, 512) && Text(InstalledVersion, 128)
        && Text(Scope, 20) && Text(Architecture, 20) && Text(Reason, 2048)
        && (CatalogSourceId is null || Text(CatalogSourceId, 100))
        && (OfferedVersion is null || Text(OfferedVersion, 128));
    private static bool Text(string? value, int limit) => value is not null && value.Length <= limit && !value.Any(char.IsControl);
}
