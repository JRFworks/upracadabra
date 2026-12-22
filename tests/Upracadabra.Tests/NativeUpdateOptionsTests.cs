using Microsoft.Management.Deployment;
using Upracadabra.Platform.Windows.AppUpdates;
using Windows.System;
using Xunit;
namespace Upracadabra.Tests;

public sealed class NativeUpdateOptionsTests
{
    [Fact] public void SilentNotepadUpdateIsScopedAndPreservesSafety()
    {
        var o=new Options();
        Assert.Throws<InvalidOperationException>(()=>NativeUpdateOptions.SetNotepadMode(o,"user"));
        NativeUpdateOptions.SetNotepadMode(o,"machine");
        Assert.Equal(PackageInstallMode.Silent,o.PackageInstallMode);
        Assert.Equal(PackageInstallerType.Nullsoft,o.InstallerType);
        Assert.Equal(PackageInstallScope.System,o.PackageInstallScope);
        Assert.Equal(ProcessorArchitecture.X64,Assert.Single(o.AllowedArchitectures));
        Assert.False(o.AllowHashMismatch); Assert.False(o.Force); Assert.False(o.AllowUpgradeToUnknownVersion);
        Assert.False(o.AcceptPackageAgreements); Assert.True(o.SkipDependencies);
    }
    [Fact]
    public void PythonMaintenanceUsesOnlyTheReviewedWinGetBundleAndFixedPassiveArguments()
    {
        var options = new Options();
        Assert.Throws<InvalidOperationException>(() => NativeUpdateOptions.SetPythonMode(options, "machine"));
        Assert.Equal("/passive /norestart", NativeUpdateOptions.SetPythonMode(options, "user"));
        Assert.Equal(PackageInstallScope.User, options.PackageInstallScope);
        Assert.Equal(ProcessorArchitecture.X64, Assert.Single(options.AllowedArchitectures));
        Assert.Equal(PackageInstallerType.Burn, options.InstallerType);
        Assert.Equal(PackageInstallMode.Default, options.PackageInstallMode);
        Assert.False(options.Force || options.AllowHashMismatch || options.AcceptPackageAgreements ||
            options.AllowUpgradeToUnknownVersion || options.BypassIsStoreClientBlockedPolicyCheck);
        Assert.True(options.SkipDependencies);
    }

    // Mirrors SDK constructor defaults, with unsafe flags deliberately supplied to
    // verify the application's boundary resets them rather than inheriting them.
    private sealed class Options : INativeUpdateOptions
    {
        public IList<ProcessorArchitecture> AllowedArchitectures {get;}=new List<ProcessorArchitecture>{ProcessorArchitecture.X64,ProcessorArchitecture.X86};
        public PackageInstallerType InstallerType {get;set;}=PackageInstallerType.Exe;
        public PackageInstallScope PackageInstallScope {get;set;}=PackageInstallScope.Any;
        public PackageInstallMode PackageInstallMode {get;set;}=PackageInstallMode.Default;
        public bool AcceptPackageAgreements {get;set;}=true;
        public bool Force {get;set;}=true;
        public bool AllowHashMismatch {get;set;}=true;
        public bool AllowUpgradeToUnknownVersion {get;set;}=true;
        public bool BypassIsStoreClientBlockedPolicyCheck {get;set;}=true;
        public bool SkipDependencies {get;set;}=false;
    }
    [Theory][InlineData("user",PackageInstallScope.UserOrUnknown)][InlineData("machine",PackageInstallScope.SystemOrUnknown)]
    public void NativeOptionsPreserveScopeWithoutHostArchitectureOrTypeOverride(string scope,PackageInstallScope expected)
    {
        var options=new Options();NativeUpdateOptions.Configure(options,scope);
        Assert.Empty(options.AllowedArchitectures);
        Assert.Equal(PackageInstallerType.Unknown,options.InstallerType);
        Assert.Equal(expected,options.PackageInstallScope);
        Assert.Equal(PackageInstallMode.Interactive,options.PackageInstallMode);
        Assert.False(options.AcceptPackageAgreements);Assert.False(options.Force);
        Assert.False(options.AllowHashMismatch);Assert.False(options.AllowUpgradeToUnknownVersion);
        Assert.False(options.BypassIsStoreClientBlockedPolicyCheck);Assert.True(options.SkipDependencies);
    }
    [Theory][InlineData("unknown")][InlineData("")]
    public void MissingScopeCannotReachNativeOperation(string scope)
        => Assert.Throws<InvalidOperationException>(()=>NativeUpdateOptions.Configure(new Options(),scope));

    [Theory]
    [InlineData("Git.Git", PackageInstallerType.Inno)]
    [InlineData("Bitwarden.Bitwarden", PackageInstallerType.Nullsoft)]
    [InlineData("Oracle.VirtualBox", PackageInstallerType.Exe)]
    public void SilentDesktopUpdatesAreRestrictedToTheReviewedVariant(string id, PackageInstallerType type)
    {
        var options = new Options();
        NativeUpdateOptions.Configure(options, "machine", id);
        Assert.Equal(type, options.InstallerType);
        Assert.Equal(ProcessorArchitecture.X64, Assert.Single(options.AllowedArchitectures));
        Assert.Equal(PackageInstallScope.System, options.PackageInstallScope);
        Assert.Equal(PackageInstallMode.Silent, options.PackageInstallMode);
        Assert.False(options.Force || options.AllowHashMismatch || options.AcceptPackageAgreements ||
            options.AllowUpgradeToUnknownVersion || options.BypassIsStoreClientBlockedPolicyCheck);
        Assert.True(options.SkipDependencies);
        Assert.Throws<InvalidOperationException>(() => NativeUpdateOptions.Configure(new Options(), "user", id));
        Assert.Throws<InvalidOperationException>(() => NativeUpdateOptions.Configure(new Options(), "machine", id + ".Other"));
    }
}
