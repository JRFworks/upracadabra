using System.Text.RegularExpressions;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;

namespace Upracadabra.Core.Store;

public static class StorePreferencePolicy
{
    public const string RuleId = "microsoft-store-cli-scoped-v1";
    private static readonly Version FirstCompatibleVersion = new(22608, 1401, 7, 0);
    // The provider additionally verifies the live command contract once per refresh.
    public static bool IsCompatibleVersion(string? value) =>
        Version.TryParse(value, out var version) && version.Revision >= 0
        && version >= FirstCompatibleVersion && version.ToString() == value;
    public const string StoreCatalogId = "StoreEdgeFD";
    public const string CurrentReason = "Microsoft Store reports this app is up to date.";
    public const string OfferReason = "Microsoft Store has an update for this app. Review it in Microsoft Store.";
    public static bool IsProductId(string? value) => value is { Length: >= 12 and <= 14 }
        && Regex.IsMatch(value, @"\A(?:9[A-Z0-9]{11}|XP[A-Z0-9]{12})\z", RegexOptions.CultureInvariant);
    public static bool IsFamily(string? value) => value is { Length: <= 100 }
        && Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9.-]{2,49}_[a-z0-9]{13}\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    public static StoreCheckOutcome GetOpinion(AppRow row, DateTimeOffset now) => row.IsStale
        ? StoreCheckOutcome.Unknown : GetOpinion(row.Installed, row.Catalog, now);
    public static StoreCheckOutcome GetOpinion(InstalledApp app, CatalogResult catalog, DateTimeOffset now)
    {
        var proof = catalog.Store;
        if (proof is null || !proof.IsBounded || proof.IsCached || proof.RuleId != RuleId || !IsCompatibleVersion(proof.CliVersion)
            || proof.Outcome is not (StoreCheckOutcome.Current or StoreCheckOutcome.UpdateAvailable)
            || proof.CheckedAt > now || now - proof.CheckedAt > TimeSpan.FromMinutes(30)
            || proof.InstalledFingerprint != UpdatePlanningRequest.Fingerprint(app)
            || app.ConflictingVersions || app.IdentityEvidenceIncomplete || app.HasConflictingKnownChannels || catalog.IdentityConflict
            || string.IsNullOrWhiteSpace(app.InstalledVersion) || app.InstalledVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            || proof.InstalledVersion != app.InstalledVersion) return StoreCheckOutcome.Unknown;
        if (proof.IdentityKind == StoreIdentityKind.MsixFamily)
        {
            if (app.InstallerType != "msix" || app.ProductCode is not null || app.Scope is not (null or "user")
                || proof.Scope != "user" || !IsFamily(app.PackageFamilyName)
                || !string.Equals(proof.QueryIdentity, app.PackageFamilyName, StringComparison.OrdinalIgnoreCase)
                || proof.Architecture is not ("x86" or "x64" or "arm" or "arm64" or "neutral")
                || app.Architecture is not null && app.Architecture != proof.Architecture) return StoreCheckOutcome.Unknown;
            var split = app.PackageFamilyName!.LastIndexOf('_');
            var fullName = $"{app.PackageFamilyName[..split]}_{proof.InstalledVersion}_{proof.Architecture}__{app.PackageFamilyName[(split + 1)..]}";
            if (!string.Equals(proof.RegistrationIdentity, fullName, StringComparison.OrdinalIgnoreCase)
                || app.IdentityEvidence.Any(x => x.Kind is "msix" or "winget-msix" && x.FullName is { Length: > 0 }
                    && !string.Equals(x.FullName, proof.RegistrationIdentity, StringComparison.OrdinalIgnoreCase))) return StoreCheckOutcome.Unknown;
        }
        else if (proof.IdentityKind == StoreIdentityKind.DesktopProduct)
        {
            if (!IsProductId(proof.QueryIdentity) || proof.CatalogSourceId != StoreCatalogId || app.PackageFamilyName is not null
                || app.InstallerType == "msix" || app.Scope is not ("user" or "machine") || proof.Scope != app.Scope
                || !Guid.TryParse(app.ProductCode, out var original) || !Guid.TryParse(proof.RegistrationIdentity, out var observed) || original != observed
                || proof.Architecture != (app.Architecture ?? "unknown")) return StoreCheckOutcome.Unknown;
        }
        else return StoreCheckOutcome.Unknown;
        if (proof.Outcome == StoreCheckOutcome.Current && proof.OfferedVersion is not null
            || proof.Outcome == StoreCheckOutcome.UpdateAvailable && proof.OfferedVersion is not null
                && NumericReleaseVersion.Compare(proof.OfferedVersion, app.InstalledVersion) != VersionRelation.Greater) return StoreCheckOutcome.Unknown;
        return proof.Outcome;
    }
    public static Uri? StorePage(StoreAssessment? proof)
    {
        var page = proof?.ProductPage;
        return page is { IsAbsoluteUri: true, Scheme: "https", Host: "apps.microsoft.com", IsDefaultPort: true }
            && page.UserInfo.Length == 0 && page.Query.Length == 0 && page.Fragment.Length == 0
            && page.AbsolutePath.StartsWith("/detail/", StringComparison.Ordinal)
            && IsProductId(page.AbsolutePath[8..].ToUpperInvariant()) ? page : null;
    }
}
