using global::Windows.Security.Cryptography;
using global::Windows.Security.Cryptography.DataProtection;

namespace Upracadabra.Platform.Windows.Store;

internal interface IDesktopApproval
{
    Task<byte[]?> ReadAsync(CancellationToken token);
    Task SaveAsync(byte[] fingerprint, CancellationToken token);
    void Clear();
}

// Store a protected digest, never the inventory, terms text, or a reusable WinGet reference.
internal sealed class LocalDesktopApproval(string dataDirectory) : IDesktopApproval
{
    private readonly string file = Path.Combine(dataDirectory, "desktop-store.approval");
    public async Task<byte[]?> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
            if (input.Length is < 1 or > 16384) throw new InvalidDataException();
            var encrypted = new byte[input.Length];
            await input.ReadExactlyAsync(encrypted, token);
            var unprotect = new DataProtectionProvider();
            var user = await unprotect.UnprotectAsync(CryptographicBuffer.CreateFromByteArray(encrypted)).AsTask(token);
            var plain = await unprotect.UnprotectAsync(user).AsTask(token);
            CryptographicBuffer.CopyToByteArray(plain, out var digest);
            if (digest.Length != 32) throw new InvalidDataException();
            return digest;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public async Task SaveAsync(byte[] fingerprint, CancellationToken token)
    {
        if (fingerprint.Length != 32) throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        var machine = await new DataProtectionProvider("LOCAL=machine")
            .ProtectAsync(CryptographicBuffer.CreateFromByteArray(fingerprint)).AsTask(token);
        var user = await new DataProtectionProvider("LOCAL=user").ProtectAsync(machine).AsTask(token);
        CryptographicBuffer.CopyToByteArray(user, out var bytes);
        Directory.CreateDirectory(dataDirectory);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                await output.WriteAsync(bytes, token);
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, file, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public void Clear()
    {
        try { File.Delete(file); }
        catch (DirectoryNotFoundException) { /* No approval was saved. */ }
    }
}
