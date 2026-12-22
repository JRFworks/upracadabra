using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;
using Upracadabra.Core.AppUpdates;

namespace Upracadabra.Platform.Windows.AppUpdates;

internal sealed record PythonInstallation(Guid Product, Guid Family, string Layout, string Registration, string Root);

// The bootstrapper is registered for the user even when the interpreter is installed
// for everyone. Verify both registrations and the signed files. Never execute a
// registry command, import Python modules or invoke an installed interpreter here.
internal static class PythonInstallationReader
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Core = @"SOFTWARE\Python\PythonCore";
    internal const int MaximumBytes = 64 * 1024 * 1024;

    internal static PythonInstallation Read(Guid product, string version)
    {
        var encoded = Encoded(version);
        var line = PythonWinGetPolicy.Stable(version) ? "3.14" : "3.15";
        using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var arp = user.OpenSubKey($@"{Uninstall}\{product:B}") ?? throw Unconfirmed();
        if (Value(arp, "DisplayName") != $"Python {version} (64-bit)" || Value(arp, "Publisher") != PythonSetupPolicy.Publisher
            || Value(arp, "DisplayVersion") != encoded || Value(arp, "BundleVersion") != encoded
            || Value(arp, "BundleProviderKey") != "CPython-" + line || arp.GetValue("Installed") is not 1
            || arp.GetValue("SystemComponent") is 1 || arp.GetValue("WindowsInstaller") is 1
            || arp.GetValue("BundleUpgradeCode") is not string[] { Length: 1 } codes
            || !Guid.TryParseExact(codes[0], "B", out var family) || family == Guid.Empty) throw Unconfirmed();
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Package Cache", product.ToString("B"));
        var name = $"python-{version}-amd64.exe";
        if (!Same(Value(arp, "BundleCachePath"), Path.Combine(cache, name))) throw Unconfirmed();
        using var folder = JournalFileAccess.AcquireRoot(cache, false);
        using var stub = JournalFileAccess.OpenVendorFile(folder, name);
        VerifyBundle(stub, Path.Combine(cache, name), product, version);

        using var key = machine.OpenSubKey(Core + @"\" + line) ?? throw Unconfirmed();
        using var path = key.OpenSubKey("InstallPath") ?? throw Unconfirmed();
        using var features = key.OpenSubKey("InstalledFeatures") ?? throw Unconfirmed();
        if (Value(key, "Version") != version || Value(key, "SysArchitecture") != "64bit" || Value(key, "SysVersion") != line)
            throw Unconfirmed();
        var location = Value(path, "") ?? throw Unconfirmed();
        var root = JournalFileAccess.NormalizeLocalRoot(location);
        if (!Same(root, location.TrimEnd('\\')) || !Same(Path.Combine(root, "python.exe"), Value(path, "ExecutablePath")))
            throw Unconfirmed();
        var options = features.GetValueNames().Order(StringComparer.Ordinal).ToArray();
        if (!options.Contains("exe") || !options.Contains("lib") ||
            options.Any(o => o is not ("exe" or "lib" or "dev" or "test" or "tcltk" or "doc" or "doc_shortcut" or "pip"
                or "Shortcuts" or "path") || Value(features, o) != encoded)) throw Unconfirmed();

        VerifyComponents(product, family, version, encoded, options, line);

        var machinePath = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.Machine) ?? "";
        var userPath = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? "";
        var onPath = options.Contains("path");
        var ahead = line == "3.14" && onPath && !SafePath(root, machinePath, true) ? FirstInterpreter(machine) : null;
        if (!SafePath(root, machinePath, onPath, ahead) || !SafePath(root, userPath, false))
            throw new InvalidOperationException("Python Setup could change which interpreter runs first. Use the release page.");

        using var runtime = JournalFileAccess.AcquireRoot(root, false);
        var binaries = new List<string>();
        foreach (var file in new[] { "python.exe", "pythonw.exe", Library(version) })
        {
            using var locked = JournalFileAccess.OpenVendorFile(runtime, file);
            var full = Path.Combine(root, file);
            var info = VerifiedInfo(locked, full);
            using var pe = new PEReader(locked, PEStreamOptions.LeaveOpen);
            if (pe.PEHeaders.CoffHeader.Machine != Machine.Amd64 || info.ProductName != "Python"
                || info.OriginalFilename != file || info.ProductVersion != version || info.FileVersion != version)
                throw Unconfirmed();
            binaries.Add(JournalFileAccess.Identity(locked.SafeFileHandle));
        }
        var layout = Hash(new { root, Directory = JournalFileAccess.DirectoryIdentity(runtime), options, machinePath, userPath });
        var registration = Hash(new { product, version, binaries, Cache = JournalFileAccess.Identity(stub.SafeFileHandle),
            Pins = FirefoxPinEvidence.Read() });
        return new(product, family, layout, registration, root);
    }

    internal static string? Component(string display, string version)
    {
        string prefix = $"Python {version} ", suffix = " (64-bit)";
        if (!display.StartsWith(prefix, StringComparison.Ordinal) || !display.EndsWith(suffix, StringComparison.Ordinal)
            || display.Length <= prefix.Length + suffix.Length) return null;
        return display[prefix.Length..^suffix.Length] switch
        {
            "Core Interpreter" => "core", "Executables" => "exe", "Standard Library" => "lib",
            "Development Libraries" => "dev", "Test Suite" => "test", "Tcl/Tk Support" => "tcltk",
            "Documentation" => "doc", "pip Bootstrap" => "pip", "Add to Path" => "path", _ => null
        };
    }

    private static void VerifyComponents(Guid product, Guid family, string version, string encoded, string[] options, string line)
    {
        var expected = options.Where(o => o is not ("Shortcuts" or "doc_shortcut")).Append("core").ToHashSet();
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var registry = RegistryKey.OpenBaseKey(hive, view);
            using var core = registry.OpenSubKey(Core);
            if (core is not null && core.GetSubKeyNames().Any(tag => tag.StartsWith(line, StringComparison.OrdinalIgnoreCase)
                && !(hive == RegistryHive.LocalMachine && view == RegistryView.Registry64 && tag == line))) throw Unconfirmed();
            using var entries = registry.OpenSubKey(Uninstall);
            if (entries is null) continue;
            if (entries.SubKeyCount > 8192) throw Unconfirmed();
            foreach (var name in entries.GetSubKeyNames())
            {
                if (hive == RegistryHive.CurrentUser && Same(name, product.ToString("B"))) continue;
                using var other = entries.OpenSubKey(name) ?? throw Unconfirmed();
                if (Same(name, product.ToString("B")) || Value(other, "BundleProviderKey") == "CPython-" + line
                    || other.GetValue("BundleUpgradeCode") is string[] codes
                        && codes.Any(code => Guid.TryParse(code, out var id) && id == family)) throw Unconfirmed();
                if (Value(other, "DisplayName") is not { } display
                    || !display.StartsWith("Python " + line + ".", StringComparison.OrdinalIgnoreCase)
                    || !display.EndsWith("(64-bit)", StringComparison.OrdinalIgnoreCase)) continue;
                // A second bundle, duplicate MSI, mixed releases, or a partial install
                // cannot authorize an all-users maintenance operation.
                if (hive != RegistryHive.LocalMachine || view != RegistryView.Registry64
                    || other.GetValue("WindowsInstaller") is not 1 || other.GetValue("SystemComponent") is not 1
                    || Value(other, "Publisher") != PythonSetupPolicy.Publisher || Value(other, "DisplayVersion") != encoded
                    || Component(display, version) is not { } part || !expected.Remove(part)) throw Unconfirmed();
            }
        }
        if (expected.Count != 0) throw Unconfirmed();
    }

    internal static void VerifyBundle(FileStream locked, string fullPath, Guid product, string version)
    {
        var expected = Encoded(version);
        var info = VerifiedInfo(locked, fullPath);
        if (info.ProductVersion != expected || info.FileVersion != expected
            || info.ProductName != $"Python {version} (64-bit)" || info.FileDescription != info.ProductName
            || info.OriginalFilename != $"python-{version}-amd64.exe") throw Unconfirmed();
        using var reader = new PEReader(locked, PEStreamOptions.LeaveOpen);
        var section = reader.PEHeaders.SectionHeaders.Single(h => h.Name == ".wixburn");
        if (section.SizeOfRawData < 24 || section.PointerToRawData < 0 || section.PointerToRawData > locked.Length - 24)
            throw Unconfirmed();
        Span<byte> header = stackalloc byte[24];
        locked.Position = section.PointerToRawData;
        locked.ReadExactly(header);
        if (!MatchesHeader(header, product)) throw Unconfirmed();
    }

    private static FileVersionInfo VerifiedInfo(FileStream locked, string file)
    {
        if (locked.Length is <= 0 or > MaximumBytes || !MozillaAuthenticode.VerifyPublisher(file, PythonSetupPolicy.Publisher))
            throw Unconfirmed();
        locked.Position = 0;
        return FileVersionInfo.GetVersionInfo(file);
    }

    private static string? Value(RegistryKey key, string name) =>
        key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static InvalidOperationException Unconfirmed() => new("Couldn’t confirm a single signed all-users Python installation.");

    // WiX Burn v2 section magic, format version and the signed bootstrapper's own bundle ID.
    internal static bool MatchesHeader(ReadOnlySpan<byte> bytes, Guid product) =>
        bytes.Length >= 24 && product != Guid.Empty && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 0x00F14300
        && BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) == 2 && new Guid(bytes.Slice(8, 16)) == product;

    private static string Encoded(string version) => PythonWinGetPolicy.Stable(version)
        ? PythonWinGetPolicy.RegistrationVersion(version) : PythonSetupPolicy.RegistrationVersion(version);

    internal static string Library(string version) => PythonWinGetPolicy.Stable(version) ? "python314.dll" : "python315.dll";

    // A second interpreter may already be first on PATH. Only recognize the
    // registered system-wide 3.15 pair. Never prepend a different interpreter.
    private static string FirstInterpreter(RegistryKey machine)
    {
        using var core = machine.OpenSubKey(Core + @"\3.15") ?? throw Unconfirmed();
        using var path = core.OpenSubKey("InstallPath") ?? throw Unconfirmed();
        using var features = core.OpenSubKey("InstalledFeatures") ?? throw Unconfirmed();
        var location = Value(path, "") ?? throw Unconfirmed();
        var root = JournalFileAccess.NormalizeLocalRoot(location);
        if (Value(core, "SysArchitecture") != "64bit" || Value(core, "SysVersion") != "3.15"
            || Value(core, "Version") is not { } version || !PythonSetupPolicy.Stable(version)
            || Value(features, "path") != PythonSetupPolicy.RegistrationVersion(version)
            || !Same(root, location.TrimEnd('\\')) || !Same(Path.Combine(root, "python.exe"), Value(path, "ExecutablePath")))
            throw Unconfirmed();
        return root;
    }

    internal static bool SafePath(string root, string entries, bool onPath, string? precedingRoot = null)
    {
        var paths = entries.Split(';').Select(p => p.Trim().Trim('"').TrimEnd('\\')).ToArray();
        string scripts = Path.Combine(root, "Scripts");
        bool Is(string path, string expected) => path.Equals(expected, StringComparison.OrdinalIgnoreCase);
        var matches = paths.Count(p => Is(p, root) || Is(p, scripts));
        if (!onPath) return matches == 0;
        if (matches != 2 || paths.Length < 2) return false;
        if (Is(paths[0], scripts) && Is(paths[1], root)) return true;
        if (precedingRoot is null || paths.Length < 4 || !Is(paths[2], scripts) || !Is(paths[3], root)) return false;
        string firstScripts = Path.Combine(precedingRoot, "Scripts");
        return Is(paths[0], firstScripts) && Is(paths[1], precedingRoot)
            && paths.Count(p => Is(p, precedingRoot) || Is(p, firstScripts)) == 2;
    }
}
