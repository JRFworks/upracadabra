using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Platform.Windows.AppUpdates;

// Ordinary, installed-aware WinGet upgrade. No independent download or execution.
// The bundle is per-user, the interpreter can be system-wide and its product ID
// rotates on patch upgrades. Capture both identities before the user confirms.
internal static class PythonNativeMaintenance
{
    internal static PythonSetupProof Bind(InstalledApp original, ReleaseMetadata release, string mappedVersion,
        string yaml, IReadOnlyList<string> products)
    {
        if (release is not { PackageId: PythonWinGetPolicy.Package, SourceId: ManifestResolver.PublicSourceId, Channel: "" }
            || PythonWinGetPolicy.Current(original) != mappedVersion || !PythonWinGetPolicy.Stable(mappedVersion)
            || !PythonWinGetPolicy.Stable(release.Version) || Version.Parse(mappedVersion) >= Version.Parse(release.Version))
            throw new InvalidOperationException("Couldn’t confirm the Python maintenance version.");
        var installed = PythonInstallationReader.Read(Guid.Parse(original.ProductCode!), mappedVersion);
        var setup = PythonSetupManifest.ReadWinGet(yaml, release.Version, installed.Family, products);
        if (setup is null || setup.Product == installed.Product)
            throw new InvalidOperationException("Couldn’t match the Python installer to this copy.");
        return new(installed.Product, installed.Family, setup.Product, release.Version, setup.Sha256,
            installed.Layout, installed.Registration);
    }

    internal static bool Ready(PythonSetupProof proof, InstalledApp app)
    {
        var version = PythonWinGetPolicy.Current(app) ?? throw new InvalidOperationException("Python changed.");
        return PythonSetupInstaller.Ready(PythonInstallationReader.Read(proof.Original, version), proof);
    }

    internal static async Task<AppUpdateResult> VerifyAsync(AppRow row, PythonSetupProof proof, NativeInstallOutcome result,
        Func<CancellationToken, Task<PythonSuccessor?>> read)
    {
        AppUpdatePreparationFailure? failure = null;
        if (result is { Status: "Ok", HResult: null or 0, InstallerCode: 0, RebootRequired: false })
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                if (await read(timeout.Token) is { } after && !timeout.IsCancellationRequested
                    && after.Installation.Product == proof.Product && after.Installation.Family == proof.Family
                    && after.Installation.Layout == proof.Layout && row.Catalog.Latest is { } release
                    && PythonWinGetPolicy.Matches(proof, row.Installed, after.Registration, release))
                    return new(true, $"Python {proof.Version} is installed.", "Ok", result.HResult, result.InstallerCode)
                    {
                        NativeStatus = result.Status,
                        CompletionEvidence = UpdateCompletionEvidence.NativeOperationCompleted,
                        PythonCompletion = new(proof, UpdatePlanningRequest.Fingerprint(row.Installed), after.Registration, DateTimeOffset.UtcNow)
                    };
            }
            catch (Exception error)
            {
                failure = AppUpdatePreparationFailure.FromException(error, AppUpdatePreparationStage.PostVerification);
            }
        }
        return NativeUpdateVerification.Complete(row, result, false, null, VersionRelation.Unknown, failure);
    }
}
