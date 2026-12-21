using System.Text.Json;
using System.Text.Json.Serialization;

namespace Upracadabra.Core.Refresh;

// A preference is never approval of a source agreement.
public sealed record ScanOptions(bool AtStartup = true, bool Animations = true, bool DesktopTermsDeferred = false);

public sealed class ScanPreferences
{
    private readonly string? file;
    public ScanOptions Current { get; private set; } = new();

    // Keep the file readable after a rollback. Old source switches no longer
    // select providers. A previous "Skip Store" still defers the desktop prompt.
    private sealed record Saved([property: JsonRequired] bool CheckStore,
        [property: JsonRequired] bool AtStartup, [property: JsonRequired] bool Animations,
        bool CheckPublishers = true, bool DesktopTermsDeferred = false);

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
            Current = new(saved.AtStartup, saved.Animations, saved.DesktopTermsDeferred || !saved.CheckStore);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Current = new(AtStartup: false);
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
                    JsonSerializer.Serialize(stream, new Saved(true, options.AtStartup, options.Animations,
                        DesktopTermsDeferred: options.DesktopTermsDeferred));
                File.Move(temp, file, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        Current = options;
    }
}
