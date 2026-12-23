using Microsoft.Win32;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Upracadabra.Core.Catalog;

namespace Upracadabra.App;

// Use an inventory witness only to locate a registration. A saved scan cannot
// supply a file name, an icon index or a command for Windows to run.
internal sealed record DesktopLogoKey(string Key, string Scope, string View, string Name, string Publisher, string Version) : LogoKey
{
    internal static DesktopLogoKey? For(AppRow row)
    {
        var app = row.Installed;
        if (row.IsStale || row.Catalog.IdentityConflict || app.IdentityEvidenceIncomplete ||
            app.ConflictingVersions || app.HasConflictingKnownChannels || app.InstanceCorrelation is not null ||
            app.Scope is not ("user" or "machine") || app.PackageFamilyName is not null || app.InstallerType == "msix" ||
            string.IsNullOrWhiteSpace(app.InstalledVersion) || string.IsNullOrWhiteSpace(app.Publisher)) return null;
        if (app.IdentityEvidence.Any(w => !w.IsBounded || w.Kind is not ("registry" or "winget-arp") ||
            w.Name != app.Name || w.Publisher != app.Publisher || w.Version != app.InstalledVersion ||
            w.Scope != app.Scope) || app.ObservedVersions.Any(v => v != app.InstalledVersion)) return null;
        var registrations = app.IdentityEvidence.Where(w => w.Kind == "registry").ToArray();
        if (registrations.Length is 0 or > 2) return null;
        var first = registrations[0];
        if (first.View is not ("32" or "64") || string.IsNullOrWhiteSpace(first.Key) ||
            first.Key is "." or ".." || first.Key.IndexOfAny(['\\', '/', '\0']) >= 0 ||
            app.ProductCode is { } code && !first.Key.Equals(code, StringComparison.OrdinalIgnoreCase) &&
                !(Guid.TryParseExact(code, "B", out var product) && Guid.TryParseExact(first.Key, "D", out var id) && product == id) ||
            registrations.Length == 2 && (app.Scope != "user" ||
                registrations[1].View != (first.View == "32" ? "64" : "32") ||
                registrations[1] with { View = first.View } != first)) return null;
        var arp = app.IdentityEvidence.Where(w => w.Kind == "winget-arp").ToArray();
        var scope = first.Scope == "user" ? "User" : "Machine";
        if (arp.Length > 1 || arp.Length == 1 && (!arp[0].Key.Equals(app.CatalogPackageId, StringComparison.OrdinalIgnoreCase) ||
            !registrations.Any(w => arp[0].Key.Equals($@"ARP\{scope}\{(w.View == "64" ? "X64" : "X86")}\{w.Key}",
                StringComparison.OrdinalIgnoreCase)))) return null;
        return new(first.Key, first.Scope, first.View, app.Name, app.Publisher, app.InstalledVersion);
    }
}

internal static class DesktopLogos
{
    internal static BitmapSource? Read(DesktopLogoKey key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var user = key.Scope == "user";
        using var root = RegistryKey.OpenBaseKey(user ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
            key.View == "64" ? RegistryView.Registry64 : RegistryView.Registry32);
        using var entry = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + key.Key, writable: false);
        if (entry is null) return null;
        string Value(string field) => entry.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
        if (Value("DisplayName") != key.Name || Value("Publisher") != key.Publisher ||
            Value("DisplayVersion") != key.Version || entry.GetValue("SystemComponent") is 1) return null;
        var icon = Value("DisplayIcon");
        if (!user && string.IsNullOrWhiteSpace(icon) && entry.GetValue("WindowsInstaller") is 1)
        {
            var registered = Platform.Windows.MsiFamilyInventorySource.MachineIcon(key.Key, key.Name, key.Publisher, key.Version);
            if (registered is not null && Parse(registered, allowExtensionless: true) is { } cached &&
                IsInstallerIcon(cached.Path, key.Key))
                return Extract(cached.Path, cached.Index, token);
        }
        var directory = Value("InstallLocation");
        // Some releases still register the launcher's former file name.
        if (string.IsNullOrWhiteSpace(icon) || key is { Scope: "machine", Publisher: "Hardcoded Software" } &&
            key.Name == "dupeGuru " + key.Version && Parse(icon) is { } old &&
            old.Path.Equals(Path.Combine(directory, "dupeGuru.exe"), StringComparison.OrdinalIgnoreCase))
            icon = KnownLocation(key, directory);
        if (Parse(icon) is not { } source) return null;
        if (AllowedRoot(source.Path, user) || IsUserInstallIcon(source.Path, key, directory))
            return Extract(source.Path, source.Index, token);
        if (!IsBundleIcon(source.Path, key, Value("BundleCachePath"))) return null;

        // Avoid the generic bootstrapper artwork shared by unrelated bundles.
        // Prefer the actual program when its separate registration agrees.
        if (key.Publisher is "Microsoft Corporation" or "Python Software Foundation" &&
            key.Name != "PowerToys (Preview) x64")
        {
            var file = ProgramResource(key, Value("BundleProviderKey"));
            return file is not null && Parse(file) is { Index: 0 } program && AllowedRoot(program.Path, user)
                ? Extract(program.Path, 0, token) : null;
        }
        return Extract(source.Path, source.Index, token);
    }

    // Some apps register their own installer icon. Require the exact same file
    // in both fields and the per-product cache folder in the correct scope.
    internal static bool IsBundleIcon(string file, DesktopLogoKey key, string bundlePath)
    {
        if (!string.Equals(Path.GetExtension(file), ".exe", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParseExact(key.Key, "B", out var id) || id == Guid.Empty ||
            !file.Equals(bundlePath, StringComparison.OrdinalIgnoreCase)) return false;
        var root = Environment.GetFolderPath(key.Scope == "user" ? Environment.SpecialFolder.LocalApplicationData
            : Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        return root.Length != 0 && string.Equals(Path.GetDirectoryName(file),
            Path.Combine(root, "Package Cache", id.ToString("B")), StringComparison.OrdinalIgnoreCase);
    }

    // A per-user app may register its own folder outside LocalAppData\Programs.
    // Accept only an executable directly in the registered location, never the
    // entire user profile, a cache, or a generic download directory.
    internal static bool IsUserInstallIcon(string file, DesktopLogoKey key, string directory)
    {
        if (key.Scope != "user" || !string.Equals(Path.GetExtension(file), ".exe", StringComparison.OrdinalIgnoreCase)) return false;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (local.Length == 0 || !file.StartsWith(local + @"\", StringComparison.OrdinalIgnoreCase)) return false;
        if (key is { Name: "Figma Agent", Key: "FigmaAgent", Publisher: "Figma, Inc." })
            return file.Equals(Path.Combine(local, "FigmaAgent", "figma_agent.exe"), StringComparison.OrdinalIgnoreCase);
        if (!string.Equals(Path.GetDirectoryName(file), directory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return false;
        var parts = file[(local.Length + 1)..].Split('\\');
        return parts.Length >= 3 && parts[0].ToUpperInvariant() is not ("TEMP" or "PACKAGES" or "PACKAGE CACHE" or "MICROSOFT" or "DOWNLOADS");
    }

    private static string? ProgramResource(DesktopLogoKey key, string provider)
    {
        if (key.Publisher == "Python Software Foundation")
        {
            var version = Core.Providers.WindowsPublisherReleases.PythonVersion(key.Name, key.Version);
            if (version is null || !key.Name.EndsWith(" (64-bit)", StringComparison.Ordinal)) return null;
            var series = Version.Parse(version).ToString(2);
            if (provider != "CPython-" + series) return null;
            var machine = PythonExecutable(RegistryHive.LocalMachine, series, version);
            var user = key.Scope == "user" ? PythonExecutable(RegistryHive.CurrentUser, series, version) : null;
            return machine is not null && user is not null ? null : machine ?? user;
        }

        if (key is not { Scope: "machine", Publisher: "Microsoft Corporation" }) return null;
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolderOption.DoNotVerify);
        if (programs.Length == 0) return null;

        if (key.Name == $"PowerShell {key.Version}-x64" &&
            Version.TryParse(key.Version, out var versionInfo) && versionInfo is { Major: 7, Revision: 0 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var releases = machine.OpenSubKey(@"SOFTWARE\Microsoft\PowerShellCore\InstalledVersions");
            if (releases is null || releases.SubKeyCount > 16) return null;
            var folder = Path.Combine(programs, "PowerShell", "7");
            foreach (var item in releases.GetSubKeyNames())
            {
                using var release = releases.OpenSubKey(item);
                if (Literal(release, "SemanticVersion") == versionInfo.ToString(3) &&
                    string.Equals(Literal(release, "InstallLocation")?.TrimEnd('\\'), folder, StringComparison.OrdinalIgnoreCase))
                    return Path.Combine(folder, "pwsh.exe");
            }
        }

        if (DotNetProduct(key.Name) is not { } product) return null;
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var runtime = root.OpenSubKey(@"SOFTWARE\dotnet\Setup\InstalledVersions\x64");
        var location = Path.Combine(programs, "dotnet");
        if (!string.Equals(Literal(runtime, "InstallLocation")?.TrimEnd('\\'), location, StringComparison.OrdinalIgnoreCase))
            return null;
        using var installed = runtime?.OpenSubKey(product.Kind);
        return installed?.GetValue(product.Release) is 1 ? Path.Combine(location, "dotnet.exe") : null;
    }

    internal static (string Kind, string Release)? DotNetProduct(string name)
    {
        if (name.Length <= 6 || !name.EndsWith(" (x64)", StringComparison.Ordinal)) return null;
        var split = name.LastIndexOf(' ', name.Length - 7);
        if (split < 0 || !Version.TryParse(name[(split + 1)..^6], out var release) ||
            release is not { Major: >= 5, Build: >= 0, Revision: -1 } || release.ToString() != name[(split + 1)..^6]) return null;
        return name[..split] switch
        {
            "Microsoft .NET SDK" => ("sdk", release.ToString()),
            "Microsoft .NET Runtime -" => (@"sharedfx\Microsoft.NETCore.App", release.ToString()),
            "Microsoft Windows Desktop Runtime -" => (@"sharedfx\Microsoft.WindowsDesktop.App", release.ToString()),
            _ => null
        };
    }

    private static string? Literal(RegistryKey? key, string field) =>
        key?.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;

    private static string? PythonExecutable(RegistryHive hive, string series, string version)
    {
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var core = root.OpenSubKey(@"SOFTWARE\Python\PythonCore\" + series);
        if (Literal(core, "Version") != version || Literal(core, "SysArchitecture") != "64bit" ||
            Literal(core, "SysVersion") != series) return null;
        using var path = core?.OpenSubKey("InstallPath");
        if (Literal(path, "") is not { Length: > 3 } folder || Literal(path, "ExecutablePath") is not { } file ||
            !file.Equals(Path.Combine(folder, "python.exe"), StringComparison.OrdinalIgnoreCase) ||
            !AllowedRoot(file, hive == RegistryHive.CurrentUser)) return null;
        return file;
    }

    private static string KnownLocation(DesktopLogoKey key, string directory)
    {
        // Only exact product layouts. Never search the disk, enumerate shortcuts
        // or fall back to an uninstall string.
        if (key.Scope != "machine" || string.IsNullOrWhiteSpace(directory)) return "";
        var file = (key.Name, key.Publisher) switch
        {
            ("Audacity 4.0", "Audacity") => @"bin\Audacity4.exe",
            (_, "Hardcoded Software") when key.Name == "dupeGuru " + key.Version => "dupeguru-win64.exe",
            ("Adobe Acrobat (64-bit)", "Adobe" or "Adobe Inc.") => @"Acrobat\Acrobat.exe",
            ("Inkscape", "Inkscape" or "Inkscape Project") => @"bin\inkscape.exe",
            _ => null
        };
        return file is null ? "" : Path.Combine(directory, file);
    }

    internal static bool IsInstallerIcon(string file, string key)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows, Environment.SpecialFolderOption.DoNotVerify);
        return windows.Length > 0 && Guid.TryParseExact(key, "B", out var id) && id != Guid.Empty &&
            string.Equals(Path.GetDirectoryName(file), Path.Combine(windows, "Installer", id.ToString("B")),
                StringComparison.OrdinalIgnoreCase);
    }

    internal static (string Path, int Index)? Parse(string raw, bool allowExtensionless = false)
    {
        if (raw.Length is 0 or > 512 || raw.Any(char.IsControl)) return null;
        var path = raw.Trim();
        var index = 0;
        var comma = path.LastIndexOf(',');
        if (comma >= 0)
        {
            if (!int.TryParse(path.AsSpan(comma + 1).Trim(), NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out index) || index is < -65535 or > 65535 or -1) return null;
            path = path[..comma].TrimEnd();
        }
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1];
        if (path.Length is < 5 or >= 260 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path[3..].IndexOfAny([':', '"', '/', '%', '*', '?', '<', '>', '|']) >= 0 ||
            path[3..].Split('\\').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') || Device(part)) ||
            !string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase) ||
            Path.GetExtension(path).ToLowerInvariant() is not (".exe" or ".dll" or ".ico") &&
                !(allowExtensionless && Path.GetExtension(path).Length == 0)) return null;
        return (path, index);
    }

    private static bool Device(string component)
    {
        var name = component.Split('.')[0].TrimEnd().ToUpperInvariant();
        return name is "CON" or "NUL" or "AUX" or "PRN" or "CONIN$" or "CONOUT$" ||
            name.Length == 4 && (name.StartsWith("COM", StringComparison.Ordinal) || name.StartsWith("LPT", StringComparison.Ordinal)) &&
            (char.IsAsciiDigit(name[3]) || name[3] is '¹' or '²' or '³');
    }

    internal static bool AllowedRoot(string path, bool user)
    {
        bool Below(Environment.SpecialFolder folder, string child = "")
        {
            var baseDir = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
            return baseDir.Length > 0 && path.StartsWith(Path.Combine(baseDir, child) + @"\", StringComparison.OrdinalIgnoreCase);
        }
        return Below(Environment.SpecialFolder.ProgramFiles) || Below(Environment.SpecialFolder.ProgramFilesX86)
            || user && Below(Environment.SpecialFolder.LocalApplicationData, "Programs");
    }

    private static BitmapSource? Extract(string path, int index, CancellationToken token)
    {
        // Do not allow alternate streams, network volumes, junctions or links.
        // Hold the file open read-only and check its final path before extraction.
        if (new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return null;
        for (var i = path.IndexOf('\\', 3); i > 0; i = path.IndexOf('\\', i + 1))
        {
            token.ThrowIfCancellationRequested();
            if (File.GetAttributes(path[..i]).HasFlag(FileAttributes.ReparsePoint)) return null;
        }
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Offline)) != 0)
            return null;
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (RandomAccess.GetLength(handle) is < 22 or > 536870912) return null;
        Span<byte> header = stackalloc byte[4];
        if (RandomAccess.Read(handle, header, 0) != 4 ||
            header is not [(byte)'M', (byte)'Z', _, _] and not [0, 0, 1, 0]) return null;
        var final = new StringBuilder(512);
        var length = GetFinalPathNameByHandleW(handle, final, (uint)final.Capacity, 0);
        if (length == 0 || length >= final.Capacity ||
            !final.ToString().Equals(@"\\?\" + path, StringComparison.OrdinalIgnoreCase)) return null;
        token.ThrowIfCancellationRequested();
        // Ask for an icon resource, never execute the program. Copy the pixels
        // before releasing the native handle on the background thread.
        IntPtr icon = IntPtr.Zero;
        try
        {
            if (ExtractIconExW(path, index, out icon, IntPtr.Zero, 1) != 1 || icon == IntPtr.Zero) return null;
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            if (bitmap.PixelWidth is < 8 or > 256 || bitmap.PixelHeight is < 8 or > 256) return null;
            bitmap.Freeze();
            return bitmap;
        }
        finally { if (icon != IntPtr.Zero) DestroyIcon(icon); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle handle, StringBuilder path, uint length, uint flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ExtractIconExW(string file, int index, out IntPtr large, IntPtr small, uint count);
    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DestroyIcon(IntPtr icon);
}
