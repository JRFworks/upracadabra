using Upracadabra.Core.Catalog;
namespace Upracadabra.Core.AppUpdates;
public enum AppUpdatePreparationStage
{
    Eligibility, InstalledIdentity, SourceConnection, LocalInstallation, CatalogCorrelation,
    ReviewedVersion, ManifestBinding, NativeApplicability, ReviewIssued, PostVerification, Reconciliation
}
public enum UpdateErrorOrigin { ManagedPolicy, Managed, Native }
public sealed record AppUpdatePreparationStep(AppUpdatePreparationStage Stage, DateTimeOffset At, string Detail,
    bool Completed = false, string? NativeStatus = null, int? NativeHResult = null,
    bool? NativeUpdateAvailable = null, ReleaseMetadata? NativeDefault = null);
public sealed record AppUpdatePreparationFailure(AppUpdatePreparationStage Stage, string Message, string Detail,
    UpdateErrorOrigin Origin, int? NativeHResult, int? ManagedHResult, IReadOnlyList<AppUpdatePreparationStep> Steps)
{
    public static AppUpdatePreparationFailure FromException(Exception error,
        AppUpdatePreparationStage stage = AppUpdatePreparationStage.Eligibility,
        IReadOnlyList<AppUpdatePreparationStep>? steps = null)
    {
        if (error is AppUpdatePreparationException preparation) return preparation.Failure;
        var origin = error is System.Runtime.InteropServices.COMException ? UpdateErrorOrigin.Native
            : error is InvalidOperationException ? UpdateErrorOrigin.ManagedPolicy : UpdateErrorOrigin.Managed;
        var detail = error.ToString();
        return new(stage, error is DesktopUpgradeBusyException ? error.Message : stage switch
        {
            AppUpdatePreparationStage.Reconciliation => "A previous update needs checking before another can start.",
            AppUpdatePreparationStage.NativeApplicability => "WinGet cannot update this installation to the reviewed version. Refresh or use its official page.",
            AppUpdatePreparationStage.PostVerification => "WinGet finished, but this installation could not be verified as updated. Refresh to check again.",
            AppUpdatePreparationStage.InstalledIdentity => "The installation changed or could not be verified. Refresh or use its official page.",
            AppUpdatePreparationStage.SourceConnection => "WinGet source check did not complete. Refresh or use its official page.",
            _ => "The update could not be prepared. Refresh or use its official page."
        },
            detail.Length <= 8192 ? detail : detail[..8192], origin,
            origin == UpdateErrorOrigin.Native ? error.HResult : null,
            origin == UpdateErrorOrigin.Native ? null : error.HResult, steps?.ToArray() ?? []);
    }
}
public sealed class AppUpdatePreparationException(AppUpdatePreparationFailure failure, Exception? inner = null)
    : InvalidOperationException(failure.Message, inner)
{
    public AppUpdatePreparationFailure Failure { get; } = failure;
}
