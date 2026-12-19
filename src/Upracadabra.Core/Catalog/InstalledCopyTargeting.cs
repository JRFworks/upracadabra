using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Catalog;

public sealed record InstalledCopySnapshot(string PackageId, string Version, string Channel, string Scope,
    string InstallerType, IReadOnlyList<string> ProductCodes, IReadOnlyList<string> PackageFamilyNames)
{
    public InstalledUpdateAssessment? UpdateAssessment { get; init; }
    public string? AssessmentIssue { get; init; }
}
public sealed record InstalledCopySearch(IReadOnlyList<InstalledCopySnapshot> Matches, bool Truncated = false);
public sealed record CurrentUserMsixRegistration(string PackageFamilyName, string FullName, string Version);
public interface IInstalledCopyCatalog
{
    Task<IReadOnlyList<CurrentUserMsixRegistration>> FindCurrentUserMsixAsync(string packageFamilyName, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<CurrentUserMsixRegistration>>([]);
    Task<InstalledCopySearch> FindLocalAsync(InstalledApp app, CancellationToken cancellationToken);
    Task<InstalledCopySearch> FindScopedAsync(InstalledApp app, string sourceId, string packageId, string scope, CancellationToken cancellationToken);
}

/// <summary>Classifies copied read-only facts. It neither issues execution proof nor merges inventory rows.</summary>
public sealed class InstalledCopyTargeting(IInstalledCopyCatalog catalog)
{
    public async Task<InstalledCopyAssessment> AssessAsync(InstalledApp app, string sourceId, string packageId, CancellationToken cancellationToken)
    {
        InstalledCopySnapshot? local = null, native = null;
        CurrentUserMsixRegistration? msixProof = null;
        InstalledCopyAssessment Result(InstalledCopyState state, string reason) =>
            new(state, app.Identity, sourceId, packageId, app.InstalledVersion, local?.Version, native?.Version, reason
                + (native?.AssessmentIssue is { } issue ? " " + issue : "")
                + (msixProof is null ? "" : $" Current-user OS registration: {msixProof.PackageFamilyName} | {msixProof.FullName} | raw version {msixProof.Version}; raw local scope: {local?.Scope}; raw scoped native scope: {native?.Scope ?? "unavailable"}; proven scope: user.")) { UpdateAssessment = native?.UpdateAssessment };
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mayProveNullMsixScope = app.Scope is null && app.InstallerType == "msix" && !string.IsNullOrWhiteSpace(app.PackageFamilyName);
            if (sourceId != ManifestResolver.PublicSourceId || string.IsNullOrWhiteSpace(packageId)
                || (app.Scope is not ("user" or "machine") && !mayProveNullMsixScope) || app.Channel is null
                || app.ConflictingVersions || app.HasConflictingKnownChannels || app.IdentityEvidenceIncomplete
                || string.IsNullOrWhiteSpace(app.InstalledVersion)
                || string.IsNullOrWhiteSpace(app.ProductCode) && string.IsNullOrWhiteSpace(app.PackageFamilyName))
                return Result(InstalledCopyState.Unknown, "Exact installation identifiers, version, channel or scope are unresolved. Use the official page.");
            var localSearch = await catalog.FindLocalAsync(app, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (localSearch.Truncated || localSearch.Matches.Count > 1)
                return Result(InstalledCopyState.Ambiguous, "Exact local registration lookup is ambiguous or truncated. Refresh or use the official page.");
            if (localSearch.Matches.Count == 0 || string.IsNullOrWhiteSpace(localSearch.Matches[0].Version))
                return Result(InstalledCopyState.Missing, "The exact local installed registration is missing. Refresh or use the official page.");
            local = localSearch.Matches[0];
            if (DesktopUpgrade.Applies(packageId) && (!local.PackageId.Equals(DesktopUpgrade.LocalId(app), StringComparison.OrdinalIgnoreCase)
                    || local.PackageFamilyNames.Count != 0)
                || !Matches(app, local) || local.Version != app.InstalledVersion || local.Channel != app.Channel
                || !string.IsNullOrWhiteSpace(app.InstallerType) && local.InstallerType != app.InstallerType)
                return Result(InstalledCopyState.Unknown, "Local identity, raw version, channel or technology differs from this registration. Refresh or use the official page.");
            var provenScope = local.Scope;
            if (local.InstallerType == "msix")
            {
                // A row/DTO saying user is insufficient. Re-prove the current-user OS
                // registration just as native review does, preserving unknown native scope.
                if (app.Scope is not (null or "user") || local.Scope is not ("unknown" or "user")
                    || string.IsNullOrWhiteSpace(app.PackageFamilyName))
                    return Result(InstalledCopyState.Unknown, "Current-user MSIX scope conflicts with this registration or local WinGet metadata. Use the official page.");
                var registrations = await catalog.FindCurrentUserMsixAsync(app.PackageFamilyName, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (registrations.Count == 0)
                    return Result(InstalledCopyState.Missing, "The exact current-user OS package registration is missing. Refresh or use the official page.");
                if (registrations.Count != 1)
                    return Result(InstalledCopyState.Ambiguous, "The current-user OS package registration is ambiguous. Refresh or use the official page.");
                var registration = registrations[0];
                if (!registration.PackageFamilyName.Equals(app.PackageFamilyName, StringComparison.OrdinalIgnoreCase)
                    || registration.Version != local.Version || string.IsNullOrWhiteSpace(registration.FullName)
                    || app.IdentityEvidence.Any(witness => witness.Kind == "msix"
                        && witness.Key.Equals(app.PackageFamilyName, StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(witness.FullName) && witness.FullName != registration.FullName))
                    return Result(InstalledCopyState.Unknown, "Current-user OS package family, raw version or retained registration changed. Refresh or use the official page.");
                msixProof = registration;
                provenScope = "user";
            }
            else if (local.Scope != app.Scope)
                return Result(InstalledCopyState.Unknown, "Local installed scope differs from this registration. Refresh or use the official page.");
            var scoped = await catalog.FindScopedAsync(app, sourceId, packageId, provenScope, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (scoped.Truncated || scoped.Matches.Count > 1)
                return Result(InstalledCopyState.Ambiguous, "Scoped installed-aware package lookup is ambiguous or truncated. Use the official page.");
            if (scoped.Matches.Count == 0 || string.IsNullOrWhiteSpace(scoped.Matches[0].Version))
                return Result(InstalledCopyState.Missing, "The scoped catalog has no installed copy for this package. Use the official page.");
            native = scoped.Matches[0];
            if (native.PackageId != packageId || native.Channel != app.Channel
                || native.Scope != "unknown" && native.Scope != provenScope || native.InstallerType != local.InstallerType
                || native.Version.Equals("unknown", StringComparison.OrdinalIgnoreCase))
                return Result(InstalledCopyState.Unknown, "Scoped installed metadata does not agree on package, version, channel, scope or technology. Use the official page.");
            if (app.ProductCode is not null && native.ProductCodes.Count > 1 || app.PackageFamilyName is not null && native.PackageFamilyNames.Count > 1)
                return Result(InstalledCopyState.Ambiguous, "Scoped installed identifiers describe multiple registrations; component ownership is unproven. Use the official page.");
            if (app.ProductCode is not null && native.ProductCodes.Count == 0 || app.PackageFamilyName is not null && native.PackageFamilyNames.Count == 0)
                return Result(InstalledCopyState.Unknown, "Scoped installed identifiers are unavailable; exact-copy targeting is unproven. Use the official page.");
            if (!Matches(app, native) || DesktopUpgrade.Applies(packageId) && native.PackageFamilyNames.Count != 0)
                return Result(InstalledCopyState.DifferentCopy, $"WinGet targets another installed copy ({native.Version}). Use the official page.");
            return Result(InstalledCopyState.Exact, "Exact local registration and scoped installed ProductCode/package family agree; native mapped version retained separately.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            return Result(InstalledCopyState.Failed, $"Installed-copy targeting check failed (0x{error.HResult:X8}). Refresh or use the official page.");
        }
    }
    private static bool Matches(InstalledApp app, InstalledCopySnapshot snapshot) =>
        AppUpdateGuards.MatchesInstalledIdentifiers(DesktopUpgrade.NativeCode(app), app.PackageFamilyName, snapshot.ProductCodes, snapshot.PackageFamilyNames);
}
