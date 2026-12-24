using Microsoft.Win32;
using System.Text.Json;

namespace Upracadabra.Platform.Windows;

// Read a single local Visual Studio Setup instance. Its metadata can only
// confirm the preselected Stable channel, never provide a URL to request.
public static class BuildToolsChannel
{
    public static bool IsStable(string key, string version) => TryRead(key, version, out _);

    internal static bool TryRead(string key, string version, out string? verifiedLocation)
    {
        verifiedLocation = null;
        if (key.Length != 8 || !key.All(char.IsAsciiHexDigit)) return false;
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
            using var entry = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + key);
            string? Text(string name) => entry?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (Text("DisplayName") != "Visual Studio Build Tools 2026" || Text("Publisher") != "Microsoft Corporation" ||
                Text("DisplayVersion") != version || Text("InstallLocation") is not { Length: > 3 } folder) return false;
            var path = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            if (path.Length < 3 || path[1] != ':' || new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return false;
            foreach (var part in new[] { "Microsoft", "VisualStudio", "Packages", "_Instances", key, "state.json" })
            {
                path = Path.Combine(path, part);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return false;
            }
            using var file = File.OpenRead(path);
            if (file.Length is < 1 or > 524288) return false;
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            if (!Matches(bytes, folder, version)) return false;
            verifiedLocation = folder;
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static bool Matches(ReadOnlyMemory<byte> bytes, string folder, string version)
    {
        const string channel = "VisualStudio.18.Release";
        const string uri = "https://aka.ms/vs/18/stable/channel";
        try
        {
            if (bytes.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) bytes = bytes[3..];
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16, AllowDuplicateProperties = false });
            var root = doc.RootElement;
            var product = root.GetProperty("product");
            var catalog = root.GetProperty("catalogInfo");
            var build = root.GetProperty("installationVersion").GetString();
            return Version.TryParse(version, out var release) && release is { Major: 18, Build: >= 0, Revision: -1 }
                && Version.TryParse(build, out var installed) && installed.Major == release.Major && installed.Minor == release.Minor
                && product.GetProperty("id").GetString() == "Microsoft.VisualStudio.Product.BuildTools"
                && product.GetProperty("version").GetString() == build
                && catalog.GetProperty("buildVersion").GetString() == build
                && catalog.GetProperty("productDisplayVersion").GetString() == version
                && catalog.GetProperty("productLineVersion").GetString() == "18"
                && catalog.GetProperty("productMilestone").GetString() == "RTW"
                && string.Equals(catalog.GetProperty("productMilestoneIsPreRelease").GetString(), "false", StringComparison.OrdinalIgnoreCase)
                && string.Equals(root.GetProperty("installationPath").GetString(), folder, StringComparison.OrdinalIgnoreCase)
                && root.GetProperty("channelId").GetString() == channel && root.GetProperty("installedChannelId").GetString() == channel
                && root.GetProperty("channelUri").GetString() == uri && root.GetProperty("installedChannelUri").GetString() == uri;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
    }
}
