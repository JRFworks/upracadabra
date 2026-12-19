using System.Net;
using System.Text;
using System.Text.Json;
namespace Upracadabra.Core.AppUpdates;
// One fixed metadata endpoint and exact derived archive resources; no redirect or URL fallback.
public sealed class FirefoxVendorMetadata
{
    public const string VersionsUrl = "https://product-details.mozilla.org/1.0/firefox_versions.json";
    private readonly HttpClient http;
    public FirefoxVendorMetadata(HttpClient? http = null) => this.http = http ?? new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None }) { Timeout = TimeSpan.FromSeconds(30) };
    public async Task<FirefoxVendorReceipt> PrepareAsync(FirefoxVendorTarget target, FirefoxInstallationProof proof, CancellationToken ct)
    {
        var latest = await ReadLatestAsync(ct);
        if (latest != target.Version) throw new InvalidOperationException("Mozilla's target changed. Refresh and review again.");
        var sums = await BytesAsync(new($"https://archive.mozilla.org/pub/firefox/releases/{latest}/SHA512SUMS"), 8_000_000, ct);
        var sha = FirefoxVendorPolicy.ParseChecksum(new UTF8Encoding(false, true).GetString(sums), latest);
        var url = new Uri(FirefoxVendorPolicy.ArtifactUrl(latest));
        using var request = new HttpRequestMessage(HttpMethod.Head, url);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        RequireResponse(response, url);
        var size = response.Content.Headers.ContentLength;
        if (size is null or <= 0 or > FirefoxVendorPolicy.MaximumInstaller) throw new InvalidOperationException("Mozilla installer size is unavailable or unsupported.");
        return new(target, url.AbsoluteUri, size.Value, sha, DateTimeOffset.UtcNow, FirefoxVendorPolicy.Recipe(proof), FirefoxVendorPolicy.Disclosure(proof));
    }
    public async Task<string> ReadLatestAsync(CancellationToken ct)
    {
        var bytes = await BytesAsync(new(VersionsUrl), 65536, ct);
        using var json = JsonDocument.Parse(bytes, new() { MaxDepth = 8 });
        if (json.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("Malformed Mozilla versions.");
        var properties = json.RootElement.EnumerateObject().ToArray();
        if (properties.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != properties.Length) throw new InvalidOperationException("Duplicate Mozilla versions field.");
        var value = json.RootElement.GetProperty("LATEST_FIREFOX_VERSION").GetString();
        return FirefoxVendorPolicy.ValidVersion(value) ? value! : throw new InvalidOperationException("Invalid Mozilla release version.");
    }
    public async Task DownloadAsync(FirefoxVendorReceipt receipt, Stream output, IProgress<AppUpdateProgress> progress, CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token); ct = linked.Token;
        if (receipt.Url != FirefoxVendorPolicy.ArtifactUrl(receipt.Target.Version) || receipt.Size is <= 0 or > FirefoxVendorPolicy.MaximumInstaller) throw new InvalidOperationException("Unreviewed installer location.");
        var url = new Uri(receipt.Url);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        RequireResponse(response, url);
        if (response.Content.Headers.ContentLength != receipt.Size) throw new InvalidOperationException("Installer size changed.");
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[65536]; long count = 0;
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA512);
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) != 0)
        {
            count += read; if (count > receipt.Size) throw new InvalidOperationException("Oversized installer.");
            hash.AppendData(buffer, 0, read); await output.WriteAsync(buffer.AsMemory(0, read), ct);
            progress.Report(new(AppUpdatePhase.Downloading, count * 100d / receipt.Size));
        }
        if (count != receipt.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(receipt.Sha512, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Installer checksum or length mismatch.");
        await output.FlushAsync(ct);
    }
    private async Task<byte[]> BytesAsync(Uri url, int maximum, CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token); ct = linked.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        RequireResponse(response, url);
        if (response.Content.Headers.ContentLength > maximum) throw new InvalidOperationException("Oversized Mozilla metadata.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct); using var output = new MemoryStream(); var buffer = new byte[8192]; int read;
        while ((read = await stream.ReadAsync(buffer, ct)) != 0) { if (output.Length + read > maximum) throw new InvalidOperationException("Oversized Mozilla metadata."); await output.WriteAsync(buffer.AsMemory(0, read), ct); }
        if (response.Content.Headers.ContentLength is { } length && length != output.Length) throw new InvalidOperationException("Truncated Mozilla metadata.");
        return output.ToArray();
    }
    private static void RequireResponse(HttpResponseMessage response, Uri exact)
    {
        if (response.StatusCode != HttpStatusCode.OK || response.RequestMessage?.RequestUri != exact || response.Headers.Location is not null
            || response.Content.Headers.ContentEncoding.Count != 0 || exact.Scheme != "https" || !string.IsNullOrEmpty(exact.UserInfo))
            throw new InvalidOperationException("Mozilla response origin, redirect or encoding rejected.");
    }
}
