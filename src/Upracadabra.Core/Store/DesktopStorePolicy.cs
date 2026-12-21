using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;

namespace Upracadabra.Core.Store;

public sealed record DesktopStoreTerms(string Source, bool Predefined, bool NoAuthentication,
    int Count, string? Label, string? Url, string? Text)
{
    public const string MicrosoftTermsUrl = "https://aka.ms/microsoft-store-terms-of-transaction";
    private bool TrustedSource => Source == StorePreferencePolicy.StoreCatalogId && Predefined && NoAuthentication;
    public bool NoAgreement => TrustedSource && Count == 0 && Label is null && Url is null && Text is null;
    public bool Reviewable => TrustedSource && Count == 1 && !string.IsNullOrWhiteSpace(Label) && Label.Length <= 128 && !Label.Any(char.IsControl)
        && Url is MicrosoftTermsUrl or "https://www.microsoft.com/en-us/store/b/terms-of-sale"
        && (Text is null || Text.Length <= 16384 && !Text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')));

    // Version the purpose as well as the exact source and every agreement field.
    public byte[] Fingerprint() => SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { Purpose = "upr-desktop-store-checks-v1", Source, Predefined, NoAuthentication, Count, Label, Url, Text }));
}

public interface IDesktopStoreChecks
{
    ScanTally? Tally => null;
    bool Enabled { get; }
    bool ReviewRequired { get; }
    Task InitializeAsync(CancellationToken token);
    Task<bool> PrepareAsync(Func<DesktopStoreTerms, Task<bool>> confirm, CancellationToken token);
    void Disable();
    Task<AppSnapshot> CheckAsync(AppSnapshot snapshot, CancellationToken token);
}

public static class DesktopStorePolicy
{
    public static bool IsEligible(InstalledApp app)
    {
        if (app.PackageFamilyName is not null || app.InstallerType == "msix" || app.Scope is not ("machine" or "user")
            || app.ConflictingVersions || app.HasConflictingKnownChannels || app.IdentityEvidenceIncomplete
            || string.IsNullOrWhiteSpace(app.InstalledVersion) || app.InstalledVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParse(app.ProductCode, out var id) || id == Guid.Empty) return false;
        var evidence = app.IdentityEvidence.Where(w => w.Kind == "registry").ToArray();
        return evidence.Length is 1 or 2 && evidence.DistinctBy(w => w.View).Count() == evidence.Length
            && evidence.All(w => w.Scope == app.Scope && w.View is "32" or "64"
                && (Guid.TryParseExact(w.Key, "B", out var key) || Guid.TryParseExact(w.Key, "D", out key)) && key == id
                && w.Version == app.InstalledVersion && w.Publisher == app.Publisher && w.PayloadRoot == evidence[0].PayloadRoot
                && SameName(w.Name, app.Name));
    }

    private static bool SameName(string registry, string observed)
    {
        if (registry == observed) return true;
        try { return registry.Normalize(NormalizationForm.FormKC) == observed.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return false; }
    }

    public static AppRow[] Candidates(AppSnapshot snapshot, DateTimeOffset now)
    {
        var unique = snapshot.Rows.Where(r => Guid.TryParse(r.Installed.ProductCode, out _))
            .GroupBy(r => Guid.Parse(r.Installed.ProductCode!)).Where(g => g.Count() == 1).Select(g => g.Single());
        return unique.Where(row => !row.IsStale && !row.Catalog.IdentityConflict && IsEligible(row.Installed)
            && row.Catalog.Store is { IdentityKind: StoreIdentityKind.DesktopProduct, IsCached: false,
                RuleId: StorePreferencePolicy.RuleId, IsBounded: true } proof
            && StorePreferencePolicy.IsCompatibleVersion(proof.CliVersion)
            && proof.Outcome != StoreCheckOutcome.Unsupported
            && (proof.Outcome != StoreCheckOutcome.Failed || proof.DesktopIssue.HasValue)
            && proof.Scope == row.Installed.Scope && proof.InstalledVersion == row.Installed.InstalledVersion
            && proof.CheckedAt <= now && now - proof.CheckedAt <= TimeSpan.FromMinutes(30)
            && proof.InstalledFingerprint == UpdatePlanningRequest.Fingerprint(row.Installed)).ToArray();
    }

    public static AppSnapshot Replace(AppSnapshot scan, IReadOnlyDictionary<AppRow, StoreAssessment> results, DateTimeOffset now)
    {
        var rows = scan.Rows.Select(row => results.TryGetValue(row, out var store)
            ? AppStatusEvaluator.Evaluate(row.Installed, row.Catalog with { Store = store }, now)
            : row).ToArray();
        var old = RefreshCoordinator.StoreWarning(scan.Rows);
        var warnings = scan.CoverageWarnings.Where(w => w != old).ToList();
        if (RefreshCoordinator.StoreWarning(rows) is { } next) warnings.Add(next);
        return scan with { Rows = rows, CoverageWarnings = warnings, Complete = warnings.Count == 0 };
    }

    public static StoreAssessment Unverified(StoreAssessment previous, DesktopCatalogIssue issue, string reason)
        => previous with { Outcome = StoreCheckOutcome.Failed, DesktopIssue = issue, QueryIdentity = "",
            RegistrationIdentity = "", ProductPage = null, CatalogSourceId = null, OfferedVersion = null, Reason = reason };

    public static AppSnapshot WithoutDesktopResults(AppSnapshot scan, DateTimeOffset now)
    {
        var replacements = Candidates(scan, now)
            .ToDictionary(r => r, r => Unverified(r.Catalog.Store!, DesktopCatalogIssue.TermsRequired,
                "Review Microsoft’s terms to match this app in the Store."), (IEqualityComparer<AppRow>)ReferenceEqualityComparer.Instance);
        return Replace(scan, replacements, now);
    }
}
