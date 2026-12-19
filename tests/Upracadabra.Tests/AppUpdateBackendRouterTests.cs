using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Xunit;
namespace Upracadabra.Tests;
public sealed class AppUpdateBackendRouterTests
{
    private static AppRow Row
    {
        get
        {
            var app = new InstalledApp("instance", "App", "Publisher", "1.0", "x86", "user", "", ["fixture"]) { ProductCode = "code" };
            return new(app, new(MatchConfidence.High, CheckOutcome.Success,
                new(ManifestResolver.PublicSourceId, "Fixture.App", "2.0", "", "x86", "exe", null), VersionRelation.Greater, DateTimeOffset.UtcNow, "exact")
            { NativeBinding = new("winget", ManifestResolver.PublicSourceId, "Fixture.App", "", "instance", "user", "x86", "code", null) { InstalledVersion = app.InstalledVersion } }, AppStatus.UpdateAvailable, false);
        }
    }
    [Fact] public async Task RegisteredProviderAndSourceDispatchBothPhases()
    {
        var backend = new Backend(); var router = new AppUpdateBackendRouter([new("winget", ManifestResolver.PublicSourceId, backend)]);
        var review = await router.PrepareAsync(Row, null, default);
        var result = await router.ApplyAsync(review, new Progress<AppUpdateProgress>(), default);
        Assert.Equal("fixture applied", result.Message); Assert.Equal(1, backend.Prepares); Assert.Equal(1, backend.Applies);
    }
    [Fact] public async Task MetadataBindingCannotBorrowNativeExecutor()
    {
        var backend = new Backend(); var router = new AppUpdateBackendRouter([new("winget", ManifestResolver.PublicSourceId, backend)]);
        var row = Row with { Catalog = Row.Catalog with { NativeBinding = Row.Catalog.NativeBinding! with { ProviderId = "mozilla" } } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => router.PrepareAsync(row, null, default)); Assert.Equal(0, backend.Prepares);
    }
    [Fact] public async Task ChangedInstanceOrReleaseSourceCannotBorrowRegisteredRoute()
    {
        var backend = new Backend(); var router = new AppUpdateBackendRouter([new("winget", ManifestResolver.PublicSourceId, backend)]);
        foreach (var row in new[] { Row with { Installed = Row.Installed with { Scope = "machine" } }, Row with { Installed = Row.Installed with { InstalledVersion = "1.5" } },
            Row with { Catalog = Row.Catalog with { Latest = Row.Catalog.Latest! with { SourceId = "other" } } } })
            await Assert.ThrowsAsync<InvalidOperationException>(() => router.PrepareAsync(row, null, default));
        Assert.Equal(0, backend.Prepares);
    }
    [Fact] public async Task ApplyRequiresReviewIssuedByThisRouter()
    {
        var backend = new Backend(); var router = new AppUpdateBackendRouter([new("winget", ManifestResolver.PublicSourceId, backend)]);
        var foreign = await backend.PrepareAsync(Row, null, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => router.ApplyAsync(foreign, new Progress<AppUpdateProgress>(), default));
        Assert.Equal(0, backend.Applies);
    }
    [Fact] public async Task CancellationBeforeDispatchReturnsNoMutationAndConsumesReview()
    {
        var backend = new Backend(); var router = new AppUpdateBackendRouter([new("winget", ManifestResolver.PublicSourceId, backend)]);
        var review = await router.PrepareAsync(Row, null, default);
        var result = await router.ApplyAsync(review, new Progress<AppUpdateProgress>(), new CancellationToken(true));
        Assert.Equal("Cancelled", result.Status); Assert.Equal(UpdateCompletionEvidence.NoMutation, result.CompletionEvidence);
        Assert.False(result.ReconciliationRequired); Assert.Equal(0, backend.Applies);
        await Assert.ThrowsAsync<InvalidOperationException>(() => router.ApplyAsync(review, new Progress<AppUpdateProgress>(), default));
    }
    private sealed class Backend : IAppUpdateBackend
    {
        public int Prepares, Applies;
        public Task<AppUpdateReview> PrepareAsync(AppRow row, IReadOnlyList<UpdateAgreement>? terms, CancellationToken ct)
        { Prepares++; return Task.FromResult(new AppUpdateReview(row, "Publisher", [], [], false, DateTimeOffset.UtcNow)); }
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct)
        { Applies++; return Task.FromResult(new AppUpdateResult(false, "fixture applied", "fixture")); }
    }
}
