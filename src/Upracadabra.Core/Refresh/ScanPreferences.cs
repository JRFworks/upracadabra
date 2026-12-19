using System.Text.Json;
using System.Text.Json.Serialization;

namespace Upracadabra.Core.Refresh;

// A preference is never approval of a source agreement.
public sealed record ScanOptions([property: JsonRequired] bool CheckStore = true,
    [property: JsonRequired] bool AtStartup = true, [property: JsonRequired] bool Animations = true,
    bool CheckPublishers = true);

public sealed class ScanPreferences
{
    private readonly string? file;
    public ScanOptions Current { get; private set; } = new();

    public ScanPreferences(string? directory = null)
    {
        if (directory is null) return;
        file = Path.Combine(directory, "scan-settings.json");
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists) return;
            if (info.Length > 2048 || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new JsonException();
            Current = JsonSerializer.Deserialize<ScanOptions>(File.ReadAllBytes(file)) ?? throw new JsonException();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Current = new(CheckStore: false, AtStartup: false, CheckPublishers: false);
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
                    JsonSerializer.Serialize(stream, options);
                File.Move(temp, file, overwrite: true);
            }
            finally { File.Delete(temp); }
        }
        Current = options;
    }
}
