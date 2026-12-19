using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Upracadabra.Core.Catalog;

namespace Upracadabra.Platform.Windows;

// Metadata only. No installed identifiers, downloaded files, shell or executable loader.
internal sealed class MicrosoftRuntimeDownload(HttpClient client)
{
    internal const int Limit = 512 * 1024;
    private static readonly HttpClient Microsoft = new(new SocketsHttpHandler
    {
        // Don't drain rejected installer bodies into the connection pool when
        // a server ignores Range or returns unexpected content.
        AllowAutoRedirect = false, UseCookies = false, Credentials = null, MaxResponseDrainSize = 0
    });
    public MicrosoftRuntimeDownload() : this(Microsoft) { }
    private readonly ConcurrentDictionary<string, Lazy<Task<RuntimeDownload>>> checks = new();
    public void Reset() => checks.Clear();

    public Task<RuntimeDownload> ReadAsync(string architecture, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (architecture is not ("x64" or "x86")) throw new ArgumentOutOfRangeException(nameof(architecture));
        return checks.GetOrAdd(architecture, arch => new(() => CheckAsync(arch, token),
            LazyThreadSafetyMode.ExecutionAndPublication)).Value.WaitAsync(token);
    }

    private async Task<RuntimeDownload> CheckAsync(string arch, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(5));
        string? version = null;
        try { version = await ReadVersionAsync(arch, budget.Token); }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        { token.ThrowIfCancellationRequested(); }
        return new(arch, version, DateTimeOffset.UtcNow);
    }

    private async Task<string?> ReadVersionAsync(string arch, CancellationToken token)
    {
        var uri = new Uri($"https://aka.ms/vc14/vc_redist.{arch}.exe");
        for (var hop = 0; hop < 2 && uri.Host == "aka.ms"; hop++)
        {
            using var head = new HttpRequestMessage(HttpMethod.Head, uri);
            using var redirect = await client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, token);
            if (redirect.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                || redirect.Headers.Location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true } next
                || next.UserInfo.Length != 0 || next.Query.Length != 0 || next.Fragment.Length != 0) return null;
            if (next.Host == "aka.ms" && !Regex.IsMatch(next.AbsolutePath,
                @$"\A/vs/[0-9]{{1,3}}/release/vc_redist\.{arch}\.exe\z", RegexOptions.CultureInvariant)) return null;
            uri = next;
        }
        if (uri.Host != "download.visualstudio.microsoft.com" || !Regex.IsMatch(uri.AbsolutePath,
            @$"\A/download/pr/[0-9a-f-]{{36}}/[0-9a-f]{{64}}/VC_redist\.{arch}\.exe\z",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Range = new RangeHeaderValue(0, Limit - 1);
        using var result = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (result.StatusCode != HttpStatusCode.PartialContent || result.Content.Headers.ContentLength != Limit
            || result.Content.Headers.ContentEncoding.Count != 0
            || result.Content.Headers.ContentRange is not { Unit: "bytes", From: 0, To: Limit - 1, Length: > Limit })
            return null;
        using var input = await result.Content.ReadAsStreamAsync(token);
        var data = new byte[Limit];
        await input.ReadExactlyAsync(data, token);
        return ParseVersion(data, arch);
    }

    internal static string? ParseVersion(ReadOnlySpan<byte> data, string arch)
    {
        // Match only the observed Microsoft v14 version-resource format. Treat
        // conflicting, truncated or changed formats as an unavailable observation.
        if (arch is not ("x86" or "x64") || data.Length > Limit || !data.StartsWith("MZ"u8)) return null;
        var key = Encoding.Unicode.GetBytes("VS_VERSION_INFO\0");
        var pos = data.IndexOf(key);
        if (pos < 6 || (pos - 6) % 4 != 0 || data[(pos + key.Length)..].IndexOf(key) >= 0) return null;
        var resource = data[(pos - 6)..];
        var size = BinaryPrimitives.ReadUInt16LittleEndian(resource);
        if (size < 92 || size > 8192 || size > resource.Length
            || BinaryPrimitives.ReadUInt32LittleEndian(resource[2..]) != 52
            || BinaryPrimitives.ReadUInt32LittleEndian(resource[40..]) != 0xFEEF04BD
            || BinaryPrimitives.ReadUInt32LittleEndian(resource[44..]) != 0x10000
            || !resource[48..56].SequenceEqual(resource[56..64])) return null;
        var ms = BinaryPrimitives.ReadUInt32LittleEndian(resource[48..]);
        var ls = BinaryPrimitives.ReadUInt32LittleEndian(resource[52..]);
        if (ms >> 16 != 14 || ls >> 16 == 0) return null;
        var version = FormattableString.Invariant($"14.{ms & 65535}.{ls >> 16}.{ls & 65535}");
        var fields = Encoding.Unicode.GetString(resource[92..size]);
        return fields.Contains("CompanyName\0\0Microsoft Corporation\0", StringComparison.Ordinal)
            && fields.Contains($"OriginalFilename\0VC_redist.{arch}.exe\0", StringComparison.OrdinalIgnoreCase)
            && fields.Contains($"ProductName\0\0Microsoft Visual C++ v14 Redistributable ({arch}) - ", StringComparison.Ordinal)
            && fields.Contains($"FileVersion\0\0{version}\0", StringComparison.Ordinal)
            && fields.Contains($"ProductVersion\0{version}\0", StringComparison.Ordinal) ? version : null;
    }
}
