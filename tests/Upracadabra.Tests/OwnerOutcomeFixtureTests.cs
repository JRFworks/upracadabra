using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class OwnerOutcomeFixtureTests
{
    [Fact]public void Supported_vendor_fixture_keeps_original_native_target_and_channel()
    {var r=OwnerOutcomeFixtures.VendorReview();FirefoxVendorBackend.RequirePreparedReview(r);Assert.Throws<InvalidOperationException>(()=>FirefoxVendorBackend.RequireReview(r));Assert.Equal("158.0",SelectedExecutionTarget.For(r.Row)!.Version);Assert.Equal("157.0.1",r.Row.Catalog.Latest!.Version);Assert.Null(r.Row.Installed.Channel);Assert.True(AppUpdateEligibility.CanReview(r.Row,DateTimeOffset.UtcNow));Assert.Contains("current schedule and other task customizations may be replaced",r.VendorReceipt!.Disclosure);}
    [Fact]public void Wrong_copy_fixture_keeps_metadata_but_only_offers_official_page()
    {var row=OwnerOutcomeFixtures.WrongCopy();Assert.False(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow));Assert.True(RowPresentation.HasPageAction(row,DateTimeOffset.UtcNow));Assert.NotNull(row.Catalog.Latest);Assert.Contains("another installed copy",RowPresentation.VersionTip(row));}
    [Fact]public async Task Pending_fixture_requires_real_recorded_ok_then_exact_activation()
    {
        var directory=Path.Combine(Path.GetTempPath(),"Upracadabra-owner-fixture-"+Guid.NewGuid().ToString("N"));
        var f=await OwnerOutcomeFixtures.PendingAsync(directory);var journal=new FileUpdateAttemptJournal(directory);
        Assert.Equal("PendingRegistration",f.Pending.Status);Assert.Equal("Ok",f.Pending.NativeStatus);
        Assert.Equal("Ok",Assert.Single((await journal.ReadAsync(default)).Attempts).NativeOutcome!.Status);
        Assert.True((await f.Recovery.CheckAsync(default)).NativeReadsPaused);
        f.Activate();var state=await f.Recovery.CheckAsync(default);Assert.False(state.NativeReadsPaused);Assert.Equal(f.Pending.AttemptId,Assert.Single(state.Activated).AttemptId);
        Assert.Empty((await journal.ReadAsync(default)).Attempts);
        // Keep isolated evidence; no cleanup traverses an owner directory.
    }
}
