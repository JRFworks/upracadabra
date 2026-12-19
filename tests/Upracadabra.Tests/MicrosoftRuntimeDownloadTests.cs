using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Upracadabra.Platform.Windows;
using Xunit;

namespace Upracadabra.Tests;

public sealed class MicrosoftRuntimeDownloadTests
{
    // Synthetic version resource only. No real executable, network or process.
    private static byte[] Header()
    {
        var buffer = new byte[MicrosoftRuntimeDownload.Limit];
        "MZ"u8.CopyTo(buffer);
        var block = buffer.AsSpan(256);
        BinaryPrimitives.WriteUInt16LittleEndian(block, 1024);
        BinaryPrimitives.WriteUInt16LittleEndian(block[2..], 52);
        Encoding.Unicode.GetBytes("VS_VERSION_INFO\0", block[6..]);
        BinaryPrimitives.WriteUInt32LittleEndian(block[40..], 0xFEEF04BD);
        BinaryPrimitives.WriteUInt32LittleEndian(block[44..], 0x10000);
        BinaryPrimitives.WriteUInt32LittleEndian(block[48..], 14u << 16 | 52u);
        BinaryPrimitives.WriteUInt32LittleEndian(block[52..], 37001u << 16);
        block[48..56].CopyTo(block[56..]);
        Encoding.Unicode.GetBytes("CompanyName\0\0Microsoft Corporation\0OriginalFilename\0VC_redist.x86.exe\0" +
            "ProductName\0\0Microsoft Visual C++ v14 Redistributable (x86) - 14.52.37001\0" +
            "FileVersion\0\014.52.37001.0\0ProductVersion\014.52.37001.0\0", block[92..]);
        return buffer;
    }

    [Fact]
    public void RequiresOneCoherentRuntimeVersionAndTheRequestedArchitecture()
    {
        var bytes = Header();
        Assert.Equal("14.52.37001.0", MicrosoftRuntimeDownload.ParseVersion(bytes, "x86"));
        Assert.Null(MicrosoftRuntimeDownload.ParseVersion(bytes, "x64"));
        Assert.Null(MicrosoftRuntimeDownload.ParseVersion(bytes.AsSpan(0, 400), "x86"));
        bytes[256 + 52]++;
        Assert.Null(MicrosoftRuntimeDownload.ParseVersion(bytes, "x86"));
        bytes[256 + 52]--;
        bytes.AsSpan(256, 1024).CopyTo(bytes.AsSpan(4096));
        Assert.Null(MicrosoftRuntimeDownload.ParseVersion(bytes, "x86"));
    }

    private sealed class Handler(string fault) : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            if (request.Method == HttpMethod.Head)
            {
                Assert.Equal("https://aka.ms/vc14/vc_redist.x86.exe", request.RequestUri!.AbsoluteUri);
                var host = fault == "host" ? "download.visualstudio.microsoft.com.invalid" : "download.visualstudio.microsoft.com";
                var file = fault == "wrong-file" ? "x64" : "x86";
                var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                redirect.Headers.Location = new($"https://{host}/download/pr/{Guid.Empty:D}/{new string('A',64)}/VC_redist.{file}.exe");
                return Task.FromResult(redirect);
            }
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("bytes=0-524287", request.Headers.Range!.ToString());
            var response = new HttpResponseMessage(fault == "whole" ? HttpStatusCode.OK : HttpStatusCode.PartialContent)
                { Content = new ByteArrayContent(Header()) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(fault == "range" ? 1 : 0, 524287, 6000000);
            return Task.FromResult(response);
        }
    }

    [Theory]
    [InlineData("ok", 2)]
    [InlineData("host", 1)]
    [InlineData("wrong-file", 1)]
    [InlineData("range", 2)]
    [InlineData("whole", 2)]
    public async Task OnlyBoundedMicrosoftRangesAreReadOncePerRefresh(string fault, int expected)
    {
        var handler = new Handler(fault);
        using var client = new HttpClient(handler);
        var source = new MicrosoftRuntimeDownload(client);
        var result = await source.ReadAsync("x86", default);
        Assert.Equal(fault == "ok" ? "14.52.37001.0" : null, result.Version);
        Assert.Equal(result, await source.ReadAsync("x86", default));
        Assert.Equal(expected, handler.Requests);
        source.Reset();
        await source.ReadAsync("x86", default);
        Assert.Equal(expected * 2, handler.Requests);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => source.ReadAsync("x86", new CancellationToken(true)));
        Assert.Equal(expected * 2, handler.Requests);
    }
}
