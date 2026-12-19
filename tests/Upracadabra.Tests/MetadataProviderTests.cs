using System.Net;
using System.Text;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Xunit;

namespace Upracadabra.Tests;
public sealed class MetadataProviderTests
{
    private static ProviderBinding Mozilla(string package = "firefox-stable") => new("mozilla", "product-details.mozilla.org", package, "", "instance", "user", "x86", "exact-code", null);
    private static ProviderBinding GitHub => new("github-releases", "github.com", "keepassxreboot/keepassxc", "", "instance", "user", "x64", "exact-code", null);
    private const string Feed = "{\"LATEST_FIREFOX_VERSION\":\"141.0\",\"FIREFOX_ESR\":\"140.2.0esr\",\"LAST_RELEASE_DATE\":\"2020-01-01\"}";
    private const string Release = "{\"id\":123,\"url\":\"https://api.github.com/repos/keepassxreboot/keepassxc/releases/123\",\"html_url\":\"https://github.com/keepassxreboot/keepassxc/releases/tag/2.7.12\",\"tag_name\":\"2.7.12\",\"draft\":false,\"prerelease\":false,\"published_at\":\"2020-01-01T00:00:00Z\",\"assets\":[{\"browser_download_url\":\"https://evil.invalid/x.exe\"}]}";
    private static readonly Uri MozillaEndpoint = new("https://product-details.mozilla.org/1.0/firefox_versions.json");
    [Fact] public async Task MozillaStableAndEsrUseDistinctReviewedFeedKeys()
    {
        using var client = new BoundedMetadataClient(new Handler(Feed)); var provider = new MozillaReleaseProvider(client);
        var stable = await provider.ObserveAsync(Mozilla(), "140.0", default);
        var esr = await provider.ObserveAsync(Mozilla("firefox-esr"), "140.1.0esr", default);
        Assert.Equal("141.0", stable.Version); Assert.Equal("140.2.0esr", esr.Version);
        Assert.Equal(VersionRelation.Greater, esr.Relation); Assert.Equal(ObservationState.Fresh, stable.State);
        Assert.True(stable.IsFresh(DateTimeOffset.UtcNow)); Assert.Equal(MozillaEndpoint, stable.MetadataUri);
    }
    [Fact] public async Task GitHubFixedRepositoryChecksIdentityAndIgnoresAssets()
    {
        using var client = new BoundedMetadataClient(new Handler(Release));
        var observation = await new GitHubReleaseProvider(client).ObserveAsync(GitHub, "2.7.11", default);
        Assert.Equal("2.7.12", observation.Version); Assert.Equal(VersionRelation.Greater, observation.Relation);
        Assert.Equal(new Uri("https://keepassxc.org/download/"), observation.OfficialPage);
        Assert.True(observation.IsFresh(DateTimeOffset.UtcNow)); Assert.Equal(2020, observation.PublishedAt?.Year);
    }
    [Fact] public async Task NotepadPlusPlusUsesReviewedRepositoryAndNumericFourPartTag()
    {
        var json = Release.Replace("keepassxreboot/keepassxc", "notepad-plus-plus/notepad-plus-plus").Replace("2.7.12", "v8.9.8.1");
        using var client = new BoundedMetadataClient(new Handler(json));
        var result = await new GitHubReleaseProvider(client).ObserveAsync(GitHub with { PackageId = "notepad-plus-plus/notepad-plus-plus" }, "8.9.7", default);
        Assert.Equal("8.9.8.1", result.Version); Assert.Equal(VersionRelation.Greater, result.Relation);
        Assert.Equal(new Uri("https://notepad-plus-plus.org/downloads/"), result.OfficialPage);
    }
    [Fact] public async Task RepositoryTagPageMismatchCannotProvideAcquisitionAuthority()
    {
        using var client = new BoundedMetadataClient(new Handler(Release.Replace("/tag/2.7.12", "/tag/2.7.11")));
        var result = await new GitHubReleaseProvider(client).ObserveAsync(GitHub, "2.7.11", default);
        Assert.Equal(ObservationState.Failed, result.State); Assert.Null(result.OfficialPage);
    }
    [Fact] public async Task UnreviewedRepositoryAndEndpointNeverSendHttp()
    {
        var handler = new Handler(Release); using var client = new BoundedMetadataClient(handler);
        await Assert.ThrowsAsync<ArgumentException>(() => new GitHubReleaseProvider(client).ObserveAsync(GitHub with { PackageId = "arbitrary/repository" }, "1.0", default));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetAsync(new("https://evil.invalid/metadata.json"), default));
        Assert.Equal(0, handler.Calls);
    }
    [Theory]
    [InlineData("keepassxreboot/keepassxc", "moved/repo")]
    [InlineData("\"prerelease\":false", "\"prerelease\":true")]
    [InlineData("\"draft\":false", "\"draft\":true")]
    [InlineData("\"tag_name\":\"2.7.12\"", "\"tag_name\":\"2.7.12\",\"tag_name\":\"9.9.9\"")]
    [InlineData("\"tag_name\":\"2.7.12\"", "\"tag_name\":\"2.7.12; powershell evil\"")]
    public async Task MaliciousMovedOrContradictoryGitHubMetadataFailsClosed(string old, string replacement)
    {
        using var client = new BoundedMetadataClient(new Handler(Release.Replace(old, replacement)));
        var result = await new GitHubReleaseProvider(client).ObserveAsync(GitHub, "2.7.11", default);
        Assert.Equal(ObservationState.Failed, result.State); Assert.Null(result.OfficialPage); Assert.Equal(VersionRelation.Unknown, result.Relation);
    }
    [Theory] [InlineData("{}")]
    [InlineData("{\"LATEST_FIREFOX_VERSION\":\"141.0b1\"}")]
    [InlineData("{\"LATEST_FIREFOX_VERSION\":\"141.0\",\"LATEST_FIREFOX_VERSION\":\"142.0\"}")]
    public async Task MalformedOrWrongChannelMozillaMetadataRemainsUncertain(string payload)
    {
        using var client = new BoundedMetadataClient(new Handler(payload));
        var result = await new MozillaReleaseProvider(client).ObserveAsync(Mozilla(), "140.0", default);
        Assert.Equal(ObservationState.Failed, result.State); Assert.Equal(VersionRelation.Unknown, result.Relation);
    }
    [Theory] [InlineData("unknown")] [InlineData("localized 2.7")] [InlineData("2.7.12-beta")] [InlineData("2,7,12")] [InlineData("02.7.12")]
    public void NonNumericVersionsAreNotInventedSemVer(string value) => Assert.Equal(VersionRelation.Unknown, NumericReleaseVersion.Compare("2.7.12", value));
    [Fact] public async Task CacheDoesNotTurnPublicationTimeIntoFreshnessOrRenewCheckTime()
    {
        var clock = new Clock(); var handler = new Handler(Feed); using var client = new BoundedMetadataClient(handler, clock);
        var first = await client.GetAsync(MozillaEndpoint, default); clock.Now += TimeSpan.FromMinutes(5);
        var second = await client.GetAsync(MozillaEndpoint, default);
        Assert.Equal(1, handler.Calls); Assert.Equal(ObservationState.Cached, second.State); Assert.Equal(first.CheckedAt, second.CheckedAt);
        clock.Now += TimeSpan.FromHours(7); handler.Status = HttpStatusCode.ServiceUnavailable;
        var failed = await client.GetAsync(MozillaEndpoint, default);
        Assert.Equal(ObservationState.Stale, failed.State); Assert.Equal(first.CheckedAt, failed.CheckedAt);
    }
    [Theory] [InlineData("{broken")] [InlineData("{}")]
    [InlineData("{\"LATEST_FIREFOX_VERSION\":\"141.0b1\",\"FIREFOX_ESR\":\"140.2.0esr\"}")]
    public async Task Malformed200RetainsLastValidatedMozillaPayloadAndRecoversAfterFailureCooldown(string invalid)
    {
        var clock = new Clock(); var handler = new Handler(Feed); using var client = new BoundedMetadataClient(handler, clock);
        var provider = new MozillaReleaseProvider(client); var first = await provider.ObserveAsync(Mozilla(), "140.0", default);
        clock.Now += TimeSpan.FromHours(7); handler.Body = invalid;
        var failed = await provider.ObserveAsync(Mozilla(), "140.0", default);
        Assert.Equal("141.0", failed.Version); Assert.Equal(ObservationState.Stale, failed.State);
        Assert.Equal(first.CheckedAt, failed.CheckedAt); Assert.False(failed.IsFresh(clock.Now));
        handler.Body = Feed.Replace("141.0", "142.0"); clock.Now += TimeSpan.FromSeconds(61);
        var recovered = await provider.ObserveAsync(Mozilla(), "140.0", default);
        Assert.Equal("142.0", recovered.Version); Assert.Equal(ObservationState.Fresh, recovered.State);
        Assert.Equal(clock.Now, recovered.CheckedAt); Assert.Equal(3, handler.Calls);
    }
    [Fact] public async Task WrongRepository200RetainsValidatedGitHubPayloadAndAllowsPromptRecovery()
    {
        var clock = new Clock(); var handler = new Handler(Release); using var client = new BoundedMetadataClient(handler, clock);
        var provider = new GitHubReleaseProvider(client); var first = await provider.ObserveAsync(GitHub, "2.7.11", default);
        clock.Now += TimeSpan.FromHours(7); handler.Body = Release.Replace("keepassxreboot/keepassxc", "moved/repo");
        var failed = await provider.ObserveAsync(GitHub, "2.7.11", default);
        Assert.Equal("2.7.12", failed.Version); Assert.Equal(ObservationState.Stale, failed.State); Assert.Equal(first.CheckedAt, failed.CheckedAt);
        handler.Body = Release.Replace("2.7.12", "2.7.13"); clock.Now += TimeSpan.FromSeconds(61);
        var recovered = await provider.ObserveAsync(GitHub, "2.7.11", default);
        Assert.Equal("2.7.13", recovered.Version); Assert.Equal(ObservationState.Fresh, recovered.State); Assert.Equal(3, handler.Calls);
    }
    [Theory] [InlineData("{broken")] [InlineData("{}")]
    public async Task MalformedCold200CannotOccupySuccessfulCacheLifetime(string invalid)
    {
        var clock = new Clock(); var handler = new Handler(invalid); using var client = new BoundedMetadataClient(handler, clock);
        var provider = new MozillaReleaseProvider(client);
        var failed = await provider.ObserveAsync(Mozilla(), "140.0", default); Assert.Equal(ObservationState.Failed, failed.State);
        handler.Body = Feed; clock.Now += TimeSpan.FromSeconds(61);
        var recovered = await provider.ObserveAsync(Mozilla(), "140.0", default);
        Assert.Equal("141.0", recovered.Version); Assert.Equal(ObservationState.Fresh, recovered.State); Assert.Equal(2, handler.Calls);
    }
    [Fact] public async Task RateLimitHasNoImmediateRetryAndHonorsBoundedCooldown()
    {
        var clock = new Clock(); var handler = new Handler(Feed) { Status = HttpStatusCode.TooManyRequests };
        using var client = new BoundedMetadataClient(handler, clock);
        var first = await client.GetAsync(MozillaEndpoint, default); await client.GetAsync(MozillaEndpoint, default);
        Assert.Equal(ObservationState.RateLimited, first.State); Assert.Equal(1, handler.Calls);
        clock.Now += TimeSpan.FromMinutes(16); handler.Status = HttpStatusCode.OK;
        Assert.Equal(ObservationState.Fresh, (await client.GetAsync(MozillaEndpoint, default)).State);
    }
    [Fact] public async Task PayloadBoundAndRedirectRejectionPreventUsefulClaims()
    {
        using var huge = new BoundedMetadataClient(new Handler(new string('x', 100)), maxBytes: 32);
        Assert.Equal(ObservationState.Failed, (await huge.GetAsync(MozillaEndpoint, default)).State);
        using var redirect = new BoundedMetadataClient(new Handler(Feed) { Status = HttpStatusCode.MovedPermanently });
        Assert.Equal(ObservationState.Failed, (await redirect.GetAsync(MozillaEndpoint, default)).State);
        using var moved = new BoundedMetadataClient(new Handler(Feed) { FinalUri = new("https://evil.invalid/moved") });
        Assert.Equal(ObservationState.Failed, (await moved.GetAsync(MozillaEndpoint, default)).State);
    }
    [Fact] public async Task CancellationIsPropagatedRatherThanCachedFailure()
    {
        using var client = new BoundedMetadataClient(new Handler(Feed)); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetAsync(MozillaEndpoint, cts.Token));
    }
    [Fact] public async Task InFlightCancellationCannotCacheFailureOrSuppressImmediateValidatedRetry()
    {
        var handler = new CancelFirstHandler(); using var client = new BoundedMetadataClient(handler);
        using var cts = new CancellationTokenSource(); var provider = new MozillaReleaseProvider(client);
        var run = provider.ObserveAsync(Mozilla(), "140.0", cts.Token);
        await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(3)); cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        var retry = await provider.ObserveAsync(Mozilla(), "140.0", default);
        Assert.Equal(ObservationState.Fresh, retry.State); Assert.Equal("141.0", retry.Version); Assert.Equal(2, handler.Calls);
    }
    [Fact] public async Task TransportTimeoutIsBoundedAndIndependentOfCallerCancellation()
    {
        using var client = new BoundedMetadataClient(new WaitingHandler(), timeout: TimeSpan.FromMilliseconds(25));
        Assert.Equal(ObservationState.Failed, (await client.GetAsync(MozillaEndpoint, default).WaitAsync(TimeSpan.FromSeconds(3))).State);
    }
    private sealed class Clock : TimeProvider { public DateTimeOffset Now = DateTimeOffset.UtcNow; public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class WaitingHandler : HttpMessageHandler
    { protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); throw new InvalidOperationException(); } }
    private sealed class CancelFirstHandler : HttpMessageHandler
    {
        public int Calls; public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Interlocked.Increment(ref Calls) == 1) { Started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); }
            return new(HttpStatusCode.OK) { RequestMessage = request, Content = new StringContent(Feed, Encoding.UTF8, "application/json") };
        }
    }
    private sealed class Handler(string body) : HttpMessageHandler
    {
        public int Calls; public string Body = body; public HttpStatusCode Status = HttpStatusCode.OK; public Uri? FinalUri;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); Calls++;
            var response = new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json"),
                RequestMessage = FinalUri is null ? request : new HttpRequestMessage(HttpMethod.Get, FinalUri) };
            response.Headers.RetryAfter = new(TimeSpan.FromMinutes(15)); return Task.FromResult(response);
        }
    }
}
