using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
namespace Upracadabra.Core.Providers;

public sealed record MetadataDocument(byte[]? Body, ObservationState State, DateTimeOffset CheckedAt, string Evidence);
public sealed class BoundedMetadataClient : IDisposable
{
    public static readonly Uri MozillaEndpoint = new("https://product-details.mozilla.org/1.0/firefox_versions.json");
    private static readonly string[] AllowedEndpoints = [MozillaEndpoint.AbsoluteUri,
        "https://api.github.com/repos/notepad-plus-plus/notepad-plus-plus/releases/latest",
        "https://api.github.com/repos/keepassxreboot/keepassxc/releases/latest",
        "https://api.github.com/repos/PowerShell/PowerShell/releases/latest", .. AdobeReleases.Endpoints,
        .. DesktopReleases.Endpoints, .. WindowsPublisherReleases.ListingEndpoints, WindowsPublisherReleases.PythonFeed.AbsoluteUri, WindowsPublisherReleases.OfficeFeed.AbsoluteUri];
    private readonly HttpClient http;
    private readonly TimeProvider clock;
    private readonly TimeSpan budget, lifetime;
    private readonly int limit;
    internal bool AllowCombinedCatalog { get; init; }
    private static HttpClientHandler Handler(DecompressionMethods compression = DecompressionMethods.None) =>
        new() { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = compression };

    internal static BoundedMetadataClient ForDesktopCatalogs() =>
        new(Handler(DecompressionMethods.GZip), maxBytes: 1048576, timeout: TimeSpan.FromSeconds(6))
            { AllowCombinedCatalog = true };
    private readonly SemaphoreSlim concurrency = new(2);
    private readonly Dictionary<string, SemaphoreSlim> gates = AllowedEndpoints.ToDictionary(x => x, _ => new SemaphoreSlim(1), StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Entry> cache = new(StringComparer.Ordinal);
    private sealed record Entry(MetadataDocument Document, DateTimeOffset RetryAt);
    public BoundedMetadataClient(HttpMessageHandler? handler = null, TimeProvider? timeProvider = null,
        TimeSpan? timeout = null, int maxBytes = 262144, TimeSpan? cacheLifetime = null)
    {
        clock = timeProvider ?? TimeProvider.System; budget = timeout ?? TimeSpan.FromSeconds(10); lifetime = cacheLifetime ?? TimeSpan.FromHours(6); limit = maxBytes;
        if (budget <= TimeSpan.Zero || budget > TimeSpan.FromSeconds(30) || lifetime <= TimeSpan.Zero || lifetime > TimeSpan.FromHours(6) || limit is < 16 or > 1048576)
            throw new ArgumentOutOfRangeException(nameof(timeout), "Metadata limits exceed the reviewed bounds.");
        http = new HttpClient(handler ?? Handler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }
    public Task<MetadataDocument> GetAsync(Uri endpoint, CancellationToken cancellationToken)
        => GetAsync(endpoint, static (body, _) => { using var json = StrictMetadataJson.Parse(body); return json.RootElement.ValueKind == JsonValueKind.Object; }, cancellationToken);
    // Admission is trusted local parser policy supplied by the observation adapter.
    // The transport owns bounds/cache/HTTP, never product or repository semantics.
    public async Task<MetadataDocument> GetAsync(Uri endpoint,
        Func<ReadOnlyMemory<byte>, DateTimeOffset, bool> admit, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!gates.TryGetValue(endpoint.AbsoluteUri, out var gate)) throw new ArgumentException("Only fixed reviewed metadata endpoints are allowed.", nameof(endpoint));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var now = clock.GetUtcNow(); cache.TryGetValue(endpoint.AbsoluteUri, out var previous);
            if (previous?.Document.Body is { } cached && !Admitted(admit, cached, previous.Document.CheckedAt))
            { cache.TryRemove(endpoint.AbsoluteUri, out _); previous = null; }
            if (previous is not null && now < previous.RetryAt) return Copy(previous.Document);
            if (previous?.Document.State is ObservationState.Fresh or ObservationState.Cached && now >= previous.Document.CheckedAt && now - previous.Document.CheckedAt < lifetime)
                return Copy(previous.Document with { State = ObservationState.Cached });
            using var timeout = new CancellationTokenSource(budget, clock);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            var acquired = false;
            try
            {
                await concurrency.WaitAsync(linked.Token); acquired = true;
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                // The larger allowance is limited to Blackmagic's combined
                // catalog and applied to the decompressed bytes.
                var bodyLimit = AllowCombinedCatalog && endpoint == WindowsPublisherReleases.ResolveFeed
                    ? WindowsPublisherReleases.CombinedLimit : limit;
                var html = endpoint.Host == "helpx.adobe.com" || WindowsPublisherReleases.IsListingPage(endpoint);
                var plain = DesktopReleases.IsTextEndpoint(endpoint);
                if (html)
                {
                    // Identify the client and ask explicitly for the English release headings we parse.
                    var version = typeof(BoundedMetadataClient).Assembly.GetName().Version?.ToString(3);
                    request.Headers.UserAgent.ParseAdd($"Upracadabra/{version} (Windows; +https://github.com/JRFworks/upracadabra)");
                    request.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
                }
                else request.Headers.UserAgent.ParseAdd("Upracadabra/metadata-observations");
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(html ? "text/html" : plain ? "text/plain" : "application/json"));
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token);
                cancellationToken.ThrowIfCancellationRequested();
                if (response.RequestMessage?.RequestUri != endpoint) return Failed(previous, endpoint, ObservationState.Failed, "Metadata endpoint moved; redirects are not accepted.", TimeSpan.FromMinutes(1), cancellationToken);
                if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden)
                {
                    var delay = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - clock.GetUtcNow()) ?? TimeSpan.FromMinutes(15);
                    delay = TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 60, 3600));
                    return Failed(previous, endpoint, ObservationState.RateLimited, "Metadata request rate limited; retry deferred.", delay, cancellationToken);
                }
                if (response.StatusCode != HttpStatusCode.OK) return Failed(previous, endpoint, ObservationState.Failed, "Metadata service unavailable or redirect rejected.", TimeSpan.FromMinutes(1), cancellationToken);
                var type = response.Content.Headers.ContentType?.MediaType;
                if (response.Content.Headers.ContentLength is { } length && length > bodyLimit ||
                    (html ? type != "text/html" : plain ? type != "text/plain" : type is not ("application/json" or "application/vnd.github+json")))
                    return Failed(previous, endpoint, ObservationState.Failed, "Metadata payload size/type rejected.", TimeSpan.FromMinutes(1), cancellationToken);
                using var body = new MemoryStream(); await using var input = await response.Content.ReadAsStreamAsync(linked.Token);
                var buffer = new byte[8192]; int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, bodyLimit + 1 - (int)body.Length)), linked.Token)) > 0)
                {
                    body.Write(buffer, 0, read);
                    if (body.Length > bodyLimit) return Failed(previous, endpoint, ObservationState.Failed, "Metadata payload exceeds size limit.", TimeSpan.FromMinutes(1), cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                var bytes = body.ToArray(); var checkedAt = clock.GetUtcNow();
                if (!Admitted(admit, bytes, checkedAt)) return Failed(previous, endpoint, ObservationState.Failed,
                    "Metadata parser rejected the response; validated cache was not replaced.", TimeSpan.FromMinutes(1), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                var result = new MetadataDocument(bytes, ObservationState.Fresh, checkedAt, "Fixed HTTPS metadata endpoint and adapter admission checked successfully.");
                cache[endpoint.AbsoluteUri] = new(result, DateTimeOffset.MinValue); return Copy(result);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            { return Failed(previous, endpoint, ObservationState.Failed, "Metadata transport failed or timed out.", TimeSpan.FromMinutes(1), cancellationToken); }
            finally { if (acquired) concurrency.Release(); }
        }
        finally { gate.Release(); }
    }
    private static bool Admitted(Func<ReadOnlyMemory<byte>, DateTimeOffset, bool> admit, byte[] body, DateTimeOffset checkedAt)
    {
        try { return admit(body, checkedAt); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return false; }
    }
    private MetadataDocument Failed(Entry? previous, Uri endpoint, ObservationState state, string evidence, TimeSpan delay, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = clock.GetUtcNow(); var old = previous?.Document;
        var result = old?.Body is null ? new MetadataDocument(null, state, now, evidence)
            : old with { State = ObservationState.Stale, Evidence = evidence + " Last successful payload retained as stale evidence." };
        cache[endpoint.AbsoluteUri] = new(result, now + delay); return Copy(result);
    }
    private static MetadataDocument Copy(MetadataDocument value) => value with { Body = value.Body?.ToArray() };
    public void Dispose() { http.Dispose(); concurrency.Dispose(); foreach (var gate in gates.Values) gate.Dispose(); }
}
