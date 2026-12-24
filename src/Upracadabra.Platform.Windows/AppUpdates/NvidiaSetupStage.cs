#if !STORE_PACKAGE
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Providers;

namespace Upracadabra.Platform.Windows.AppUpdates;

// One reviewed Windows x64 App installer. No driver packages, web-supplied
// paths, redirects, installer options or reuse of a previous download.
internal sealed class NvidiaSetupStage : IDisposable
{
    internal const long MaximumBytes = 384L * 1024 * 1024;
    private const string FileName = "installer.exe";
    private readonly string parent, name, directoryId, version;
    private readonly JournalFileAccess.RootLease directory;
    private string? fileId;
    private FileStream? locked;
    private bool fetched, disposed;
    internal string Executable => Path.Combine(directory.Path, FileName);

    internal static Uri Download(string version)
    {
        if (!NumericReleaseVersion.TryParse(version, false, out var parts) || parts is not [11, _, _, > 0])
            throw new InvalidDataException("Unsupported NVIDIA App version.");
        return new($"https://us.download.nvidia.com/nvapp/client/{version}/x64/NVIDIA_app_v{version}_x64.exe");
    }

    internal NvidiaSetupStage(string storage, string version)
    {
        _ = Download(version);
        this.version = version;
        using var lease = JournalFileAccess.AcquireRoot(storage, true);
        parent = lease.Path;
        if (Directory.EnumerateFileSystemEntries(parent).Take(4).Count() >= 4)
            throw new IOException("Check previous NVIDIA setup attempts first.");
        name = Guid.NewGuid().ToString("N");
        directory = JournalFileAccess.AcquireRoot(Path.Combine(parent, name), true);
        try { directoryId = JournalFileAccess.DirectoryIdentity(directory); }
        catch { directory.Dispose(); throw; }
    }

    internal async Task FetchAsync(HttpClient client, IProgress<AppUpdateProgress> progress, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (fileId is not null) throw new InvalidOperationException();
        var uri = Download(version);
        progress.Report(new(AppUpdatePhase.Downloading));
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK || response.RequestMessage?.RequestUri?.AbsoluteUri != uri.AbsoluteUri
            || response.Content.Headers.ContentEncoding.Count != 0 || response.Content.Headers.ContentLength is not long expected
            || expected is <= 0 or > MaximumBytes) throw new InvalidDataException("Unexpected NVIDIA download.");
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var output = JournalFileAccess.OpenVendorFile(directory, FileName, create: true))
        {
            fileId = JournalFileAccess.Identity(output.SafeFileHandle);
            var buffer = new byte[81920];
            var reported = -1;
            long received = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, ct)) > 0)
            {
                received += count;
                if (received > expected) throw new InvalidDataException();
                digest.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), ct);
                var percent = (int)(received * 100 / expected);
                if (percent != reported) progress.Report(new(AppUpdatePhase.Downloading, reported = percent));
            }
            if (received != expected) throw new InvalidDataException();
            output.Flush(true);
        }

        // This comparison guards the handoff from writer to locked reader.
        // Only the trusted publisher signature authenticates the download.
        locked = JournalFileAccess.OpenVendorFile(directory, FileName);
        if (JournalFileAccess.Identity(locked.SafeFileHandle) != fileId || locked.Length != expected)
            throw new InvalidDataException("NVIDIA file changed.");
        var actual = await SHA256.HashDataAsync(locked, ct);
        if (!CryptographicOperations.FixedTimeEquals(digest.GetHashAndReset(), actual))
            throw new InvalidDataException("NVIDIA download changed.");
        fetched = true;
    }

    internal void Verify()
    {
        if (disposed || !fetched || locked is null || Directory.EnumerateFileSystemEntries(directory.Path).Take(2).Count() != 1
            || JournalFileAccess.DirectoryIdentity(directory) != directoryId ||
            !MozillaAuthenticode.VerifyPublisher(Executable, "NVIDIA Corporation"))
            throw new InvalidDataException("NVIDIA signature verification failed.");
        var info = FileVersionInfo.GetVersionInfo(Executable);
        if (info is not { CompanyName: "NVIDIA Corporation", FileDescription: "NVIDIA App", ProductName: "NVIDIA App",
                OriginalFilename: "NvidiaAppSetupInt.exe", InternalName: "NvidiaAppSetupInt" }
            || info.ProductVersion != version)
            throw new InvalidDataException("The installer does not match this NVIDIA App release.");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        locked?.Dispose();
        directory.Dispose();
        JournalFileAccess.ReleaseVendorStage(parent, name, directoryId, fileId, safeToRelease: true);
    }
}
#endif
