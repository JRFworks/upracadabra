using Microsoft.Management.Deployment;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;

namespace Upracadabra.Tests;

public sealed class InstallerAccessTests
{
    private static AppRow Example(InstallerAccess access, string? version = null)
    {
        var row = BatchElevationTests.Review().Row;
        var copy = row.Catalog.InstalledCopy!;
        var assessment = copy.UpdateAssessment!;
        var release = assessment.DefaultRelease!;
        return row with { Catalog = row.Catalog with { InstalledCopy = copy with {
            UpdateAssessment = assessment with { Installer = new(release.PackageId, version ?? release.Version,
                release.Channel, access) }
        } } };
    }

    [Theory]
    [InlineData(InstallerAccess.Standard, true, true)]
    [InlineData(InstallerAccess.SelfElevating, true, true)]
    [InlineData(InstallerAccess.CallerElevation, true, true)]
    [InlineData(InstallerAccess.ProhibitedElevation, true, true)]
    [InlineData(InstallerAccess.Unconfirmed, false, true)]
    [InlineData(InstallerAccess.SignIn, false, false)]
    public void OnlyKnownSupportedRoutesEnterTheQueue(InstallerAccess access, bool batch, bool individual)
    {
        var row = Example(access);
        var now = DateTimeOffset.UtcNow;
        var supported = !UpdateDistribution.IsStore || access != InstallerAccess.CallerElevation;
        Assert.Equal(batch && supported, AppUpdateEligibility.CanBatch(row, now));
        Assert.Equal(individual && supported, RowPresentation.CanReviewHere(row, now));
        Assert.True(RowPresentation.HasNewerObservation(row, now));
        if (!supported || !individual) Assert.NotNull(RowPresentation.BlockReasonHere(row));
    }

    [Fact]
    public void AccessIsBoundToTheScannedDefaultAndCannotOverrideAnIdentityOrPinCheck()
    {
        var row = Example(InstallerAccess.Standard, "4.0");
        var now = DateTimeOffset.UtcNow;
        Assert.False(AppUpdateEligibility.CanBatch(row, now));
        Assert.True(AppUpdateEligibility.CanReview(row, now));
        var current = Example(InstallerAccess.SelfElevating);
        var copy = current.Catalog.InstalledCopy!;
        var pinned = current with { Catalog = current.Catalog with { InstalledCopy = copy with
            { UpdateAssessment = copy.UpdateAssessment! with { IsUpdateAvailable = false } } } };
        Assert.False(AppUpdateEligibility.CanBatch(pinned, now));
        Assert.False(AppUpdateEligibility.CanBatch(current with { IsStale = true }, now));
        Assert.False(AppUpdateEligibility.CanBatch(current with { FollowUp = PreviousUpdate.ReviewIndividually }, now));
    }

    [Fact]
    public void InstallerSelectionAndAuthenticationFailuresCannotImplyCallerPermission()
    {
        static InstallerAccess Inspect(ElevationRequirement requirement, PackageInstallerScope scope = PackageInstallerScope.System,
            AuthenticationType auth = AuthenticationType.None) =>
            NativeInstallerAccess.Classify("machine", PackageInstallerType.Inno, scope, auth, requirement);
        Assert.Equal(InstallerAccess.Unconfirmed, Inspect((ElevationRequirement)999));
        Assert.Equal(InstallerAccess.Unconfirmed, NativeInstallerAccess.Classify("machine",
            PackageInstallerType.Portable, PackageInstallerScope.System, AuthenticationType.None,
            ElevationRequirement.Unknown));
        Assert.Equal(InstallerAccess.Unconfirmed, Inspect(ElevationRequirement.ElevationRequired, PackageInstallerScope.User));
        Assert.Equal(InstallerAccess.SignIn, Inspect(ElevationRequirement.Unknown, auth:AuthenticationType.MicrosoftEntraId));
        Assert.Equal(InstallerAccess.SelfElevating, Inspect(ElevationRequirement.ElevatesSelf));
        Assert.Equal(InstallerAccess.CallerElevation, Inspect(ElevationRequirement.ElevationRequired));
        Assert.False(NativeElevationPolicy.ConsistentAccess(InstallerAccess.CallerElevation, true, true));
        Assert.False(NativeElevationPolicy.ConsistentAccess(InstallerAccess.CallerElevation, false, false));
        Assert.False(NativeElevationPolicy.ConsistentAccess(InstallerAccess.SelfElevating, true, false));
        Assert.False(NativeElevationPolicy.ConsistentAccess(InstallerAccess.ProhibitedElevation, true, false));
        Assert.True(NativeElevationPolicy.ConsistentAccess(InstallerAccess.SelfElevating, false, true));
        Assert.True(NativeElevationPolicy.ConsistentAccess(InstallerAccess.CallerElevation, true, false));
    }
}
