using System.Text.Json;
using System.Text.Json.Serialization;

namespace Upracadabra.Core.Refresh;

// A preference is never approval of a source agreement.
public sealed record ScanOptions(bool AtStartup = true, bool Animations = true, bool CheckStore = true, bool DarkMode = false,
    bool ConfirmIndividualUpdates = true);

public sealed class ScanPreferences
{
    private readonly string? file;
    public ScanOptions Current { get; private set; } = new();

    // Keep the on-disk shape readable by earlier builds. A previous "Not now"
    // postponed desktop matching, it did not decline all Store checks.
    private sealed record Saved([property: JsonRequired] bool CheckStore,
        [property: JsonRequired] bool AtStartup, [property: JsonRequired] bool Animations,
        bool CheckPublishers = true, bool DesktopTermsDeferred = false, bool DarkMode = false,
        bool ConfirmIndividualUpdates = true);

    public ScanPreferences(string? directory = null)
    {
        if (directory is null) return;
        file = Path.Combine(directory, "scan-settings.json");
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists) return;
            if (info.Length > 2048 || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new JsonException();
            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllBytes(file)) ?? throw new JsonException();
            Current = new(saved.AtStartup, saved.Animations, saved.CheckStore, saved.DarkMode, saved.ConfirmIndividualUpdates);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Current = new(AtStartup: false, CheckStore: false);
        }
    }

    public void Save(ScanOptions options)
    {
        if (file is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    JsonSerializer.Serialize(stream, new Saved(options.CheckStore, options.AtStartup, options.Animations,
                        DesktopTermsDeferred: !options.CheckStore, DarkMode: options.DarkMode,
                        ConfirmIndividualUpdates: options.ConfirmIndividualUpdates));
                // Windows can briefly deny an atomic replacement while another
                // reader still has the previous settings open. Retry just the
                // rename, never the choice or the Store consent operation.
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        File.Move(temp, file, overwrite: true);
                        break;
                    }
                    catch (Exception error) when (attempt < 2 && File.Exists(file) &&
                        error is UnauthorizedAccessException or IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) })
                    {
                        Thread.Sleep(10 * (attempt + 1));
                    }
                }
            }
            finally { File.Delete(temp); }
        }
        Current = options;
    }
}
