using Microsoft.Management.Deployment;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;

namespace Upracadabra.Platform.Windows.AppUpdates;

// Inspect the exact default returned by the installed catalog while it is
// alive. No installer is downloaded, started or authorized by this check.
internal static class NativeInstallerAccess
{
    internal readonly record struct Inspection(InstallerCheck Check, string? Type)
    {
        // The installed product may itself be MSI-based while the reviewed
        // update runs an EXE. Never guess from the previous registration.
        internal bool SupportsRuntimeRestart(Core.Inventory.InstalledApp app, ReleaseMetadata target, string yaml) =>
            Type == "burn" && Check.Matches(target) && Check.Access is InstallerAccess.Standard or InstallerAccess.SelfElevating
            && AppUpdateGuards.DeclaresRuntimeRestart(app, target, yaml);

        internal bool SupportsMsiCodes(bool onlyWindowsInstaller) =>
            onlyWindowsInstaller && Type is "msi" or "wix"
            && Check.Access is InstallerAccess.Standard or InstallerAccess.SelfElevating
                or InstallerAccess.CallerElevation or InstallerAccess.ProhibitedElevation;
    }

    internal static Inspection Inspect(PackageVersionInfo version, ReleaseMetadata target,
        string scope, InstallOptions? preparedOptions = null)
    {
        Inspection Result(InstallerAccess access, string? type = null) =>
            new(new(target.PackageId, target.Version, target.Channel, access), type);
        try
        {
            if (target.SourceId != ManifestResolver.PublicSourceId || version.PackageCatalog.Info.Id != target.SourceId
                || version.Id != target.PackageId || version.Version != target.Version || version.Channel != target.Channel)
                return Result(InstallerAccess.Unconfirmed);
            var options = preparedOptions ?? NativeUpdateOptions.Create(scope,
                DesktopUpgrade.Applies(target.PackageId) ? target.PackageId : null);
            if (!version.HasApplicableInstaller(options)) return Result(InstallerAccess.Unconfirmed);
            var candidate = version.GetApplicableInstaller(options);
            if (candidate is null) return Result(InstallerAccess.Unconfirmed);
            if (options.InstallerType != PackageInstallerType.Unknown && candidate.InstallerType != options.InstallerType
                || options.PackageInstallScope == PackageInstallScope.System && candidate.Scope != PackageInstallerScope.System
                || options.PackageInstallScope == PackageInstallScope.User && candidate.Scope != PackageInstallerScope.User
                || options.AllowedArchitectures.Count != 0 && !options.AllowedArchitectures.Contains(candidate.Architecture))
                return Result(InstallerAccess.Unconfirmed);
            var auth = candidate.AuthenticationInfo?.AuthenticationType ?? AuthenticationType.None;
            var type = candidate.InstallerType;
            return Result(Classify(scope, type, candidate.Scope, auth, candidate.ElevationRequirement),
                type.ToString().ToLowerInvariant());
        }
        catch (Exception)
        {
            // An older SDK or a failed preview cannot erase an installed-aware
            // offer. The user can still request a fresh single-app review.
            return Result(InstallerAccess.Unconfirmed);
        }
    }

    internal static InstallerAccess Classify(string scope, PackageInstallerType type, PackageInstallerScope targetScope,
        AuthenticationType auth, ElevationRequirement requirement)
    {
        if (auth is AuthenticationType.MicrosoftEntraId or AuthenticationType.MicrosoftEntraIdForAzureBlobStorage)
            return InstallerAccess.SignIn;
        if (auth != AuthenticationType.None || !Enum.IsDefined(type)
            || !AppUpdateGuards.IsSupportedInstallerType(type.ToString().ToLowerInvariant())
            || !Enum.IsDefined(targetScope) || scope is not ("user" or "machine")
            || targetScope == PackageInstallerScope.User && scope != "user"
            || targetScope == PackageInstallerScope.System && scope != "machine")
            return InstallerAccess.Unconfirmed;
        return requirement switch
        {
            ElevationRequirement.ElevationRequired => InstallerAccess.CallerElevation,
            ElevationRequirement.ElevatesSelf => InstallerAccess.SelfElevating,
            ElevationRequirement.ElevationProhibited => InstallerAccess.ProhibitedElevation,
            // No elevation declaration. Never use this to grant elevation.
            ElevationRequirement.Unknown => InstallerAccess.Standard,
            _ => InstallerAccess.Unconfirmed
        };
    }
}
