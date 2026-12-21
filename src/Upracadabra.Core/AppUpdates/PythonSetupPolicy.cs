using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;

namespace Upracadabra.Core.AppUpdates;

public interface IPythonSetupSource
{
    Task<PythonSetupProof?> CheckAsync(InstalledApp installation, string version, CancellationToken ct);
}

// Identifies the current installation and exact replacement without keeping local paths.
public sealed record PythonSetupProof(Guid Original, Guid Family, Guid Product, string Version,
    string Sha256, string Layout, string Registration);

public sealed record PythonSetupCompletion(PythonSetupProof Proof, string Before, InstalledApp Successor, DateTimeOffset ObservedAt);

public static class PythonSetupPolicy
{
    public const string Arguments = "/passive /norestart";
    public const string Adapter = "python-windows-setup";
    public const string Source = "www.python.org";
    public const string Package = "Python.Python.3.15";
    public const string Publisher = "Python Software Foundation";

    public const string InUse = "PythonInUse";
    public const string Changed = "PythonChanged";
    public const string Administrator = "PythonAdministrator";
    public const string PendingMessage = "Python Setup finished. Select Check now to verify the new version.";

    // UI and diagnostics use the same controlled messages, never installer output.
    public static string StopReason(string status) => status switch
    {
        InUse => "Close apps using Python 3.15, then try again.",
        Changed => "The Python update changed. Select Check now.",
        Administrator => "Open Upracadabra normally to update Python.",
        _ => "Couldn’t verify Python Setup. No installer started."
    };

    public static bool Stable(string? version) => Version.TryParse(version, out var parsed)
        && parsed is { Major: 3, Minor: 15, Build: >= 0 and <= 65, Revision: -1 } && parsed.ToString() == version;

    public static string RegistrationVersion(string version) => Stable(version)
        ? $"3.15.{Version.Parse(version).Build * 1000 + 150}.0" : throw new ArgumentException("Unsupported Python release.");

    public static Uri Installer(string version) => Stable(version)
        ? new($"https://www.python.org/ftp/python/{version}/python-{version}-amd64.exe") : throw new ArgumentException("Unsupported Python release.");

    public static bool IsRegistration(InstalledApp app) =>
        app is { Scope: "user", InstallerType: "exe", Publisher: Publisher, Architecture: null or "x64" }
        && app.Channel is null or ""
        && WindowsPublisherReleases.Mapping(app) is { PackageId: WindowsPublisherReleases.Python, NativeChannel: "3.15-64" }
        && Guid.TryParseExact(app.ProductCode, "B", out var id) && id != Guid.Empty
        && app.IdentityEvidence.Any(e => e is { Kind: "registry", View: "64" })
        && string.Equals(app.CatalogPackageId, $@"ARP\User\X64\{app.ProductCode}", StringComparison.OrdinalIgnoreCase);

    internal static string? Candidate(InstalledApp app, CatalogResult catalog, DateTimeOffset now)
    {
        if (catalog is not { Outcome: CheckOutcome.Unmatched, IdentityConflict: false, Confidence: MatchConfidence.None,
            NativeBinding: null, InstalledCopy: null, Latest: null, NativeTargetProof: null, VendorTarget: null, Servicing: null,
            Observations: [var only], DisplayLatest: { Relation: VersionRelation.Greater, Version: { } next,
                Binding: { ProviderId: WindowsPublisherReleases.Id, SourceId: Source, PackageId: WindowsPublisherReleases.Python,
                    ReleaseChannel: "3.15-64", IndependentIdentity: true } } display }
            || display != only || !display.IsFresh(now) || !display.Binding.Binds(app)
            || display.MetadataUri != WindowsPublisherReleases.PythonFeed || !Stable(next)
            || display.OfficialPage != WindowsPublisherReleases.PythonReleasePage(next, "3.15-64")
            || !IsRegistration(app) || AppStatusEvaluator.IsStale(catalog, now)
            || WindowsPublisherReleases.PythonVersion(app.Name, app.InstalledVersion) is not { } old
            || Version.Parse(next) <= Version.Parse(old)) return null;
        return next;
    }

    internal static bool IsHash(string? hash) => hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitUpper);

    public static bool Binds(InstalledApp app, CatalogResult catalog, DateTimeOffset now) =>
        catalog.PythonSetup is { } p && Candidate(app, catalog, now) is { } next && p.Version == next
        && Guid.TryParseExact(app.ProductCode, "B", out var original) && p.Original == original
        && p.Family != Guid.Empty && p.Product != Guid.Empty && p.Product != original
        && p.Family != original && p.Product != p.Family
        && IsHash(p.Sha256) && IsHash(p.Layout) && IsHash(p.Registration);

    public static bool IsSuccessor(PythonSetupProof proof, InstalledApp successor) =>
        proof.Original != proof.Product && proof.Product != Guid.Empty && Stable(proof.Version)
        && IsRegistration(successor) && Guid.Parse(successor.ProductCode!) == proof.Product
        && WindowsPublisherReleases.PythonVersion(successor.Name, successor.InstalledVersion) == proof.Version;

    // Replace the completed row with a publisher observation, without granting a
    // new native mapping or retaining installation authority across restarts.
    public static AppRow? Project(BatchItemOutcome item, AppRow current, DateTimeOffset now)
    {
        if (item is not { Disposition: BatchItemDisposition.Updated, ConfirmedRow: { } approved,
            NativeResult: { VerifiedUpdated: true, ReconciliationRequired: false, InstallerCode: 0, RestartReported: false,
                CompletionEvidence: UpdateCompletionEvidence.NativeOperationCompleted, PythonCompletion: { } completion } }
            || current.IsStale || current.Catalog.PythonSetup != completion.Proof
            || approved.Catalog.PythonSetup != completion.Proof || item.Row.Catalog.PythonSetup != completion.Proof
            || !Binds(current.Installed, current.Catalog, now) || !IsSuccessor(completion.Proof, completion.Successor)
            || completion.ObservedAt > now || now - completion.ObservedAt > TimeSpan.FromMinutes(5)
            || completion.Before != UpdatePlanningRequest.Fingerprint(current.Installed)
            || completion.Before != UpdatePlanningRequest.Fingerprint(item.Row.Installed)
            || completion.Before != UpdatePlanningRequest.Fingerprint(approved.Installed)) return null;
        var installed = completion.Successor;
        var mapping = WindowsPublisherReleases.Mapping(installed)!;
        var binding = IndependentIdentityRules.Bind(installed,
            new(mapping.NativePackageId, mapping.NativeChannel, true, "Signed Python installation verified."), mapping);
        var observed = current.Catalog.DisplayLatest! with { Binding = binding, Relation = VersionRelation.Equal };
        var result = new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown,
            completion.ObservedAt, "Verified the signed Python installation after setup.")
            { Observations = [observed], DisplayLatest = observed };
        return AppStatusEvaluator.Evaluate(installed, result, now);
    }

    public static ReleaseMetadata Release(PythonSetupProof proof) =>
        new(Source, Package, proof.Version, "3.15-64", "x64", "burn", Installer(proof.Version))
        { Scope = "machine", Sha256 = proof.Sha256 };
}
