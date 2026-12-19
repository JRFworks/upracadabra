using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;
using Xunit;
namespace Upracadabra.Tests;
public class SelfUpdateServiceTests
{
    private static string Feed => Path.Combine(Path.GetTempPath(), "Upracadabra-test-releases");
    private static SelfUpdatePolicy Policy => new("JRF.Upracadabra", "win-x64-stable", "x64", "0.1.0", Feed);
    private static SelfUpdateOffer Offer => new(Guid.NewGuid(), "JRF.Upracadabra", "0.1.1", "win-x64-stable", "x64", Feed);
    [Fact] public async Task CheckNeverDownloadsOrApplies() { var backend = new Backend(); var service = new SelfUpdateService(backend, Policy, () => true); Assert.NotNull(await service.CheckAsync(CancellationToken.None)); Assert.Equal(0, backend.Downloads); Assert.Equal(0, backend.Applies); }
    [Fact] public void DurableDataLeaseExcludesSecondInstanceAndPreservesExistingData()
    {
        var path = Path.Combine(Path.GetTempPath(), "Upracadabra-tests-" + Guid.NewGuid()); Directory.CreateDirectory(path); File.WriteAllText(Path.Combine(path, "preserved.txt"), "keep");
        try { using (var first = new OwnInstanceLease(path)) Assert.Throws<IOException>(() => new OwnInstanceLease(path)); using var next = new OwnInstanceLease(path); Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "preserved.txt"))); }
        finally { Directory.Delete(path, true); }
    }
    [Theory] [InlineData("identity")] [InlineData("version")] [InlineData("channel")] [InlineData("arch")] [InlineData("feed")] [InlineData("prerelease")]
    public async Task InvalidOfferCannotDownloadOrApply(string invalid)
    {
        var offer = invalid switch { "identity" => Offer with { PackageId = "Other.App" }, "version" => Offer with { Version = "0.0.9" }, "channel" => Offer with { Channel = "beta" }, "arch" => Offer with { Architecture = "x86" }, "feed" => Offer with { FeedDirectory = "https://example.invalid" }, _ => Offer with { Version = "0.1.1-beta" } };
        var backend = new Backend { Offer = offer }; var service = new SelfUpdateService(backend, Policy, () => true);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.CheckAsync(CancellationToken.None)); Assert.Equal(0, backend.Downloads); Assert.Equal(0, backend.Applies);
    }
    [Fact] public async Task UncheckedOfferCannotBeApplied() { var backend = new Backend(); var service = new SelfUpdateService(backend, Policy, () => true); await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallAsync(Offer, null, CancellationToken.None)); Assert.Equal(0, backend.Downloads); }
    [Fact] public async Task CancelBeforeApplyRetainsStagedUpdateWithoutApplying()
    {
        using var ct = new CancellationTokenSource(); var backend = new Backend { AfterDownload = ct.Cancel }; var service = new SelfUpdateService(backend, Policy, () => true);
        var offer = (await service.CheckAsync(ct.Token))!; await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.InstallAsync(offer, null, ct.Token)); Assert.Equal(1, backend.Downloads); Assert.Equal(0, backend.Applies);
    }
    [Fact] public async Task IntegrityFailurePreventsApply() { var backend = new Backend { FailDownload = true }; var service = new SelfUpdateService(backend, Policy, () => true); var offer = (await service.CheckAsync(CancellationToken.None))!; await Assert.ThrowsAsync<InvalidDataException>(() => service.InstallAsync(offer, null, CancellationToken.None)); Assert.Equal(0, backend.Applies); }
    [Fact] public async Task AnotherInstancePreventsApply() { var alone = true; var backend = new Backend { AfterDownload = () => alone = false }; var service = new SelfUpdateService(backend, Policy, () => alone); var offer = (await service.CheckAsync(CancellationToken.None))!; await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallAsync(offer, null, CancellationToken.None)); Assert.Equal(0, backend.Applies); }
    [Fact] public async Task ExplicitInstallDownloadsThenApplies() { var backend = new Backend(); var service = new SelfUpdateService(backend, Policy, () => true); var offer = (await service.CheckAsync(CancellationToken.None))!; await service.InstallAsync(offer, null, CancellationToken.None); Assert.Equal(new[] { "download", "apply" }, backend.Calls); }
    [Fact] public async Task RepeatedRequestsCannotOverlap() { var release = new TaskCompletionSource(); var backend = new Backend { HoldDownload = release.Task }; var service = new SelfUpdateService(backend, Policy, () => true); var offer = (await service.CheckAsync(CancellationToken.None))!; var first = service.InstallAsync(offer, null, CancellationToken.None); await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallAsync(offer, null, CancellationToken.None)); release.SetResult(); await first; Assert.Equal(1, backend.Applies); }
    [Fact] public async Task DiskFullDownloadFailureReleasesGateAndAllowsExplicitRetry()
    {
        var backend = new Backend { DownloadException = new IOException("Disk full") }; var service = new SelfUpdateService(backend, Policy, () => true);
        var offer = (await service.CheckAsync(CancellationToken.None))!; await Assert.ThrowsAsync<IOException>(() => service.InstallAsync(offer, null, CancellationToken.None));
        Assert.Equal(0, backend.Applies); backend.DownloadException = null; await service.InstallAsync(offer, null, CancellationToken.None); Assert.Equal(1, backend.Applies);
    }
    [Fact] public async Task ApplyFailureReleasesGateAndRequiresAnExplicitRetry()
    {
        var backend = new Backend { ApplyException = new IOException("Apply failed") }; var service = new SelfUpdateService(backend, Policy, () => true);
        var offer = (await service.CheckAsync(CancellationToken.None))!; await Assert.ThrowsAsync<IOException>(() => service.InstallAsync(offer, null, CancellationToken.None));
        Assert.Equal(1, backend.Applies); backend.ApplyException = null; await service.InstallAsync(offer, null, CancellationToken.None); Assert.Equal(2, backend.Applies);
    }
    [Fact] public void DiskFullFeedbackExplainsRecoveryWithoutAnApplyClaim()
    { var text = SelfUpdateFailureMessages.Explain(new DiskFullException()); Assert.Contains("disk space", text, StringComparison.OrdinalIgnoreCase); Assert.Contains("try again", text, StringComparison.OrdinalIgnoreCase); }
    private sealed class DiskFullException : IOException { public DiskFullException() { HResult = unchecked((int)0x80070070); } }
    private sealed class Backend : ISelfUpdateBackend
    {
        public SelfUpdateOffer? Offer = SelfUpdateServiceTests.Offer; public int Downloads, Applies; public bool FailDownload; public Exception? DownloadException, ApplyException; public Action? AfterDownload; public Task? HoldDownload; public List<string> Calls = [];
        public Task<SelfUpdateOffer?> CheckAsync(CancellationToken ct) => Task.FromResult(Offer);
        public async Task DownloadAndValidateAsync(SelfUpdateOffer offer, IProgress<int>? progress, CancellationToken ct) { Downloads++; Calls.Add("download"); if(HoldDownload is not null) await HoldDownload; if(DownloadException is not null) throw DownloadException; if(FailDownload) throw new InvalidDataException("Corrupt package"); AfterDownload?.Invoke(); }
        public Task<InstallerHandoffResult> LaunchInstallerAsync(SelfUpdateOffer offer, CancellationToken ct) { Applies++; Calls.Add("apply"); if(ApplyException is not null) throw ApplyException; return Task.FromResult(InstallerHandoffResult.Started); }
    }
}
