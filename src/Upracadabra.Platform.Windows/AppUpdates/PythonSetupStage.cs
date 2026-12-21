using System.Net;
using System.Security.Cryptography;
using Upracadabra.Core.AppUpdates;

namespace Upracadabra.Platform.Windows.AppUpdates;

// Each attempt owns a new directory. Keep the executable and the empty CPython
// answer file open without write/delete sharing until the installer has finished.
internal sealed class PythonSetupStage : IDisposable
{
    private const string Answer = "unattend.xml";
    private readonly string parent, name, version, filename;
    private readonly JournalFileAccess.RootLease directory;
    private readonly string directoryId;
    private string? installerId, answerId;
    private FileStream? installer, answer;
    private bool disposed;
    internal string Executable => Path.Combine(directory.Path, filename);
    internal bool Started { get; set; }
    internal bool Completed { get; set; }

    internal PythonSetupStage(string storage, string version)
    {
        this.version = version;
        filename = PythonSetupPolicy.Installer(version).Segments[^1];
        using var lease = JournalFileAccess.AcquireRoot(storage, true);
        parent = lease.Path;
        if (Directory.EnumerateFileSystemEntries(parent).Take(4).Count() >= 4)
            throw new IOException("Check previous Python setup attempts before downloading another installer.");
        name = Guid.NewGuid().ToString("N");
        directory = JournalFileAccess.AcquireRoot(Path.Combine(parent, name), true);
        try { directoryId = JournalFileAccess.DirectoryIdentity(directory); }
        catch { directory.Dispose(); throw; }
    }

    internal async Task FetchAsync(HttpClient client, PythonSetupProof proof, IProgress<AppUpdateProgress> progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (proof.Version != version || installerId is not null || answerId is not null) throw new InvalidOperationException();
        var uri = PythonSetupPolicy.Installer(version);
        progress.Report(new(AppUpdatePhase.Downloading));
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK || response.RequestMessage?.RequestUri?.AbsoluteUri != uri.AbsoluteUri
            || response.Content.Headers.ContentEncoding.Count != 0 || response.Content.Headers.ContentLength is not long expected
            || expected is <= 0 or > PythonInstallationReader.MaximumBytes) throw new InvalidDataException();
        await using var input = await response.Content.ReadAsStreamAsync(ct);
        await using (var file = JournalFileAccess.OpenVendorFile(directory, filename, create: true))
        {
            installerId = JournalFileAccess.Identity(file.SafeFileHandle);
            byte[] buffer = new byte[81920];
            int count, reported = -1;
            long written = 0;
            while ((count = await input.ReadAsync(buffer, ct)) > 0)
            {
                written += count;
                if (written > expected) throw new InvalidDataException();
                await file.WriteAsync(buffer.AsMemory(0, count), ct);
                int percent = (int)(written * 100 / expected);
                if (percent != reported) progress.Report(new(AppUpdatePhase.Downloading, reported = percent));
            }
            if (written != expected) throw new InvalidDataException();
            file.Flush(true);
        }
        installer = JournalFileAccess.OpenVendorFile(directory, filename);
        if (JournalFileAccess.Identity(installer.SafeFileHandle) != installerId || installer.Length != expected
            || Convert.ToHexString(await SHA256.HashDataAsync(installer, ct)) != proof.Sha256) throw new InvalidDataException();

        // Setup reads unattend.xml from its source folder before parsing options.
        using (var config = JournalFileAccess.OpenVendorFile(directory, Answer, create: true))
        {
            answerId = JournalFileAccess.Identity(config.SafeFileHandle);
            config.Write("<Options/>"u8);
            config.Flush(true);
        }
        answer = JournalFileAccess.OpenVendorFile(directory, Answer);
        if (JournalFileAccess.Identity(answer.SafeFileHandle) != answerId || answer.Length != 10
            || !SHA256.HashData(answer).AsSpan().SequenceEqual(SHA256.HashData("<Options/>"u8)))
            throw new InvalidDataException();
    }

    internal void Verify(PythonSetupProof proof)
    {
        if (disposed || installer is null || answer is null || proof.Version != version
            || Directory.EnumerateFileSystemEntries(directory.Path).Take(3).Count() != 2
            || JournalFileAccess.DirectoryIdentity(directory) != directoryId)
            throw new InvalidOperationException("Unexpected Python setup files.");
        installer.Position = 0;
        if (Convert.ToHexString(SHA256.HashData(installer)) != proof.Sha256) throw new InvalidDataException();
        PythonInstallationReader.VerifyBundle(installer, Executable, proof.Product, version);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        answer?.Dispose();
        installer?.Dispose();
        directory.Dispose();
        if (!Started || Completed) JournalFileAccess.ReleasePythonStage(parent, name, directoryId, installerId, version, answerId);
    }
}
