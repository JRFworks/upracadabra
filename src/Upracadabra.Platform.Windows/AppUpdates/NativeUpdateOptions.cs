using Microsoft.Management.Deployment;
using System.Runtime.CompilerServices;
using Windows.System;
[assembly: InternalsVisibleTo("Upracadabra.Tests")]
[assembly: InternalsVisibleTo("Upracadabra")]
namespace Upracadabra.Platform.Windows.AppUpdates;

// A narrow boundary allows options policy tests without a registered WinGet COM
// server. Production uses the real SDK object through this property adapter.
internal interface INativeUpdateOptions
{
    IList<ProcessorArchitecture> AllowedArchitectures { get; }
    PackageInstallerType InstallerType { get; set; }
    PackageInstallScope PackageInstallScope { get; set; }
    PackageInstallMode PackageInstallMode { get; set; }
    bool AcceptPackageAgreements { get; set; }
    bool Force { get; set; }
    bool AllowHashMismatch { get; set; }
    bool AllowUpgradeToUnknownVersion { get; set; }
    bool BypassIsStoreClientBlockedPolicyCheck { get; set; }
    bool SkipDependencies { get; set; }
}
internal static class NativeUpdateOptions
{
    internal static void Configure(INativeUpdateOptions options,string scope,string? desktopPackage = null)
    {
        var requiredScope=scope switch { "user"=>PackageInstallScope.UserOrUnknown,"machine"=>PackageInstallScope.SystemOrUnknown,
            _=>throw new InvalidOperationException("Installed scope is missing.") };
        // The SDK constructor supplies host preferences. Empty means no caller
        // override: native installed/user-intent architecture selection applies.
        options.AllowedArchitectures.Clear();
        options.InstallerType=PackageInstallerType.Unknown;
        options.PackageInstallScope=requiredScope;
        options.PackageInstallMode=PackageInstallMode.Interactive;
        options.AcceptPackageAgreements=false;
        options.Force=false;
        options.AllowHashMismatch=false;
        options.AllowUpgradeToUnknownVersion=false;
        options.BypassIsStoreClientBlockedPolicyCheck=false;
        options.SkipDependencies=true;
        if (desktopPackage is null) return;
        if (scope != "machine") throw new InvalidOperationException("The desktop installation scope changed.");
        options.InstallerType = desktopPackage switch
        {
            "Git.Git" => PackageInstallerType.Inno,
            "Bitwarden.Bitwarden" => PackageInstallerType.Nullsoft,
            "Oracle.VirtualBox" => PackageInstallerType.Exe,
            _ => throw new InvalidOperationException("Unsupported desktop installer.")
        };
        options.AllowedArchitectures.Add(ProcessorArchitecture.X64);
        options.PackageInstallScope = PackageInstallScope.System;
        options.PackageInstallMode = PackageInstallMode.Silent;
    }
    // WinGet matches the bootstrapper in the user scope even for an all-users
    // runtime. Let the signed bundle recover its existing scope and features.
    internal static string SetPythonMode(INativeUpdateOptions options, string scope)
    {
        if (scope != "user") throw new InvalidOperationException("The Python bundle scope changed.");
        Configure(options, scope);
        options.PackageInstallScope = PackageInstallScope.User;
        options.InstallerType = PackageInstallerType.Burn;
        options.AllowedArchitectures.Add(ProcessorArchitecture.X64);
        options.PackageInstallMode = PackageInstallMode.Default;
        return Core.AppUpdates.PythonSetupPolicy.Arguments;
    }

    internal static void SetPythonMode(InstallOptions options, string scope) =>
        options.ReplacementInstallerArguments = SetPythonMode(new SdkOptions(options), scope);

    // Only after a fresh check of the reviewed x64 all-users installer.
    internal static void SetNotepadMode(INativeUpdateOptions options, string scope)
    {
        if (scope != "machine") throw new InvalidOperationException("Machine scope required.");
        Configure(options, scope);
        options.PackageInstallScope = PackageInstallScope.System;
        options.AllowedArchitectures.Add(ProcessorArchitecture.X64);
        options.InstallerType = PackageInstallerType.Nullsoft;
        options.PackageInstallMode = PackageInstallMode.Silent;
    }
    internal static void SetNotepadMode(InstallOptions options, string scope) => SetNotepadMode(new SdkOptions(options), scope);
    internal static InstallOptions Create(string scope, string? desktopPackage = null)
    {
        var options=new InstallOptions();
        Configure(new SdkOptions(options),scope,desktopPackage);
        return options;
    }
    private sealed class SdkOptions(InstallOptions options) : INativeUpdateOptions
    {
        public IList<ProcessorArchitecture> AllowedArchitectures=>options.AllowedArchitectures;
        public PackageInstallerType InstallerType { get=>options.InstallerType;set=>options.InstallerType=value; }
        public PackageInstallScope PackageInstallScope { get=>options.PackageInstallScope;set=>options.PackageInstallScope=value; }
        public PackageInstallMode PackageInstallMode { get=>options.PackageInstallMode;set=>options.PackageInstallMode=value; }
        public bool AcceptPackageAgreements { get=>options.AcceptPackageAgreements;set=>options.AcceptPackageAgreements=value; }
        public bool Force { get=>options.Force;set=>options.Force=value; }
        public bool AllowHashMismatch { get=>options.AllowHashMismatch;set=>options.AllowHashMismatch=value; }
        public bool AllowUpgradeToUnknownVersion { get=>options.AllowUpgradeToUnknownVersion;set=>options.AllowUpgradeToUnknownVersion=value; }
        public bool BypassIsStoreClientBlockedPolicyCheck { get=>options.BypassIsStoreClientBlockedPolicyCheck;set=>options.BypassIsStoreClientBlockedPolicyCheck=value; }
        public bool SkipDependencies { get=>options.SkipDependencies;set=>options.SkipDependencies=value; }
    }
}
