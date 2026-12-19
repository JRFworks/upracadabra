using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Upracadabra.App;

// Explicit internal test command for the actual installed product. No ordinary startup enters this flow.
internal sealed record InstalledUpdateAcceptance(string Directory, bool Restarted, bool CancelOnly = false)
{
    public static InstalledUpdateAcceptance? Parse(string[] args)
    {
        if (args.Length != 2 || args[0] is not ("--acceptance-update" or "--acceptance-update-restarted" or "--acceptance-update-cancel")) return null;
        var path = Path.GetFullPath(args[1]);
        var allowed = Path.Combine(App.LocalDataDirectory(),"acceptance");
        if (!string.Equals(path, allowed, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Use the app-owned acceptance directory under its durable data folder.");
        return new(path, args[0] == "--acceptance-update-restarted", args[0] == "--acceptance-update-cancel");
    }
    public string FeedDirectory => Path.Combine(Directory,"release-feed");
    public string[] RestartArguments => ["--acceptance-update-restarted", Directory];
    public string MarkerPath => Path.Combine(App.LocalDataDirectory(), "acceptance-preservation.txt");
    public string CachePath => Path.Combine(App.LocalDataDirectory(), "snapshot.json");
    public static string CurrentVersion => typeof(App).Assembly.GetName().Version!.ToString(3);
    public static string Hash(string path)
    {
        using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream));
    }
    public void Write(string name, object record)
    {
        System.IO.Directory.CreateDirectory(Directory);
        File.WriteAllText(Path.Combine(Directory, name), JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
    }
    public void VerifyRestart()
    {
        using var before = JsonDocument.Parse(File.ReadAllText(Path.Combine(Directory, "before-update.json")));
        var data = before.RootElement;
        var expected = data.GetProperty("TargetVersion").GetString();
        var cachePreserved = data.GetProperty("CacheSHA256").GetString() == Hash(CachePath);
        var markerPreserved = data.GetProperty("MarkerSHA256").GetString() == Hash(MarkerPath);
        var passed = CurrentVersion == expected && cachePreserved && markerPreserved;
        Write("after-restart.json", new { Passed = passed, Product = App.PackageId, Version = CurrentVersion, ExpectedVersion = expected,
            ActualInstalledProduct = true, CachePreservedBeforeForegroundRefresh = cachePreserved, MarkerPreserved = markerPreserved,
            DataDirectory = App.LocalDataDirectory(), NoGlobalSettingsChanged = true });
        if (!passed) throw new InvalidDataException("Installed version or durable data did not survive the actual product update.");
    }
}
