using System.Runtime.InteropServices;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public sealed class PreparationFailureTests
{
    [Theory] [InlineData(false, "2.0")] [InlineData(true, "1.5")]
    public void NativeApplicabilityRejectionRetainsActualTupleAndManagedCodeProvenance(bool available, string defaultVersion)
    {
        var target = new ReleaseMetadata(ManifestResolver.PublicSourceId, "CanvasCraft.CanvasCraft", "2.0", "", "unknown", "unknown", null);
        var native = target with { Version = defaultVersion };
        var error = Assert.Throws<AppUpdatePreparationException>(() => NativeUpdatePolicy.RequirePinAwareTarget(target, available, native));
        Assert.Equal(AppUpdatePreparationStage.NativeApplicability, error.Failure.Stage);
        Assert.Equal(UpdateErrorOrigin.ManagedPolicy, error.Failure.Origin);
        Assert.Null(error.Failure.NativeHResult); Assert.Equal(unchecked((int)0x80131509), error.Failure.ManagedHResult);
        Assert.Equal(available, error.Failure.Steps.Last().NativeUpdateAvailable);
        Assert.Equal(native, error.Failure.Steps.Last().NativeDefault);
        Assert.DoesNotContain("0x80131509", error.Message); Assert.Contains("Check now", error.Message);
    }
    [Fact] public void NoFailureMessageRequiresAnUnnamedRefreshOrAnUnverifiedWebsite()
    {
        foreach (var stage in Enum.GetValues<AppUpdatePreparationStage>())
        {
            var failure = AppUpdatePreparationFailure.FromException(new InvalidOperationException("Private diagnostic"), stage);
            Assert.DoesNotContain("refresh", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("official page", failure.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Private diagnostic", failure.Message);
        }
    }
    [Fact] public void NativeComErrorAndManagedPolicyErrorRemainDistinct()
    {
        var native = AppUpdatePreparationFailure.FromException(new COMException("Native connection failed", unchecked((int)0x80070005)), AppUpdatePreparationStage.SourceConnection);
        Assert.Equal(UpdateErrorOrigin.Native, native.Origin); Assert.Equal(unchecked((int)0x80070005), native.NativeHResult); Assert.Null(native.ManagedHResult);
        var policy = AppUpdatePreparationFailure.FromException(new InvalidOperationException("Exact target rejected"), AppUpdatePreparationStage.NativeApplicability);
        Assert.Equal(UpdateErrorOrigin.ManagedPolicy, policy.Origin); Assert.Null(policy.NativeHResult); Assert.NotNull(policy.ManagedHResult);
    }
}
