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
            AppUpdatePreparationStage.NativeApplicability => "WinGet couldn’t offer this version for your installation. Select Check now to see the latest options.",
            AppUpdatePreparationStage.PostVerification => "The installer finished. Select Check now to verify the installed version.",
            AppUpdatePreparationStage.InstalledIdentity or AppUpdatePreparationStage.LocalInstallation =>
                "We couldn’t confirm the installed version. The app may have changed since the last scan.",
            AppUpdatePreparationStage.SourceConnection => "WinGet couldn’t reach its catalog. Select Check now to try again.",
            AppUpdatePreparationStage.CatalogCorrelation => "WinGet couldn’t match this app to a single installation. Select Check now to try again.",
            AppUpdatePreparationStage.ManifestBinding => "We couldn’t verify the installer for this version. Select Check now to check for a newer release.",
            _ => "We couldn’t prepare this update. Select Check now to try again."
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
