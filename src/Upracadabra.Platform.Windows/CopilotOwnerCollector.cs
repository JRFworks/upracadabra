using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using Upracadabra.Core.Inventory;

namespace Upracadabra.Platform.Windows;

// Exact, read-only evidence for the reviewed desktop-app migration. No generic
// same-root, branding, or certificate-subject correlation is performed.
internal static class CopilotOwnerCollector
{
    internal const string OfficeFamily = "Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe";
    internal const string LegacyFamily = "Microsoft.Copilot_8wekyb3d8bbwe";
    private const string Publisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private const string ProgId = "AppXxw4jnm4q55m79hm4h6m7smzwsvhbm4vj";
    private const string LegacyAumid = "Microsoft.Copilot_8wekyb3d8bbwe!App";

    internal static string? RegisteredRoot(string fullName)
    {
        if (fullName.Length > 512 || fullName.IndexOfAny(['\\', '/']) >= 0) return null;
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages\" + fullName, false);
        return key?.GetValue("PackageRootFolder", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    internal static string? TryRegisteredRoot(string fullName)
    {
        try { return RegisteredRoot(fullName); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return null; }
    }

    internal static InstalledInstanceCorrelation? TryRead(string officeFullName, CancellationToken token)
    {
        try { return Read(officeFullName, token); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception
            or System.Xml.XmlException or ArgumentException or CryptographicException or InvalidOperationException)
        { return null; }
    }

    private static InstalledInstanceCorrelation? Read(string full, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (full.Length > 512 || !full.StartsWith("Microsoft.MicrosoftOfficeHub_", StringComparison.Ordinal)
            || !full.EndsWith("__8wekyb3d8bbwe", StringComparison.Ordinal)) return null;
        using var machine32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
        using var arp = machine32.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Microsoft Copilot", false);
        if (arp is null) return null;
        string? Arp(string field) => arp.GetValue(field, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        var version = Arp("DisplayVersion"); var root = BoundedLocalPath(Arp("InstallLocation"));
        if (version is null || version.Length > 64 || !Regex.IsMatch(version, @"\A[0-9]{1,8}(\.[0-9]{1,8}){3}\z", RegexOptions.CultureInvariant)
            || root is null || IsReparse(root)
            || Arp("Publisher") != "Microsoft Corporation" || Arp("DisplayName") != "Copilot") return null;
        var expectedOffice = $"Microsoft.MicrosoftOfficeHub_{version}_neutral__8wekyb3d8bbwe";
        var legacy = $"Microsoft.Copilot_{version}_neutral__8wekyb3d8bbwe";
        if (full != expectedOffice || RegisteredRoot(full) is not { } officeRoot || RegisteredRoot(legacy) is not { } legacyRoot
            || !SamePath(root, officeRoot) || !SamePath(root, legacyRoot)) return null;

        using var machine64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var repository = machine64.OpenSubKey(@"SOFTWARE\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\PackageRepository\Packages\" + full, false);
        var metadataRoot = BoundedLocalPath(repository?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);
        if (metadataRoot is null || !Path.GetFileName(metadataRoot).Equals(full, StringComparison.OrdinalIgnoreCase)) return null;
        var manifestPath = Path.Combine(metadataRoot, "AppxManifest.xml");
        var manifest = new FileInfo(manifestPath);
        if (!manifest.Exists || manifest.Length is <= 0 or > 2_000_000 || IsReparse(manifestPath)) return null;
        var manifestBytes = File.ReadAllBytes(manifestPath);
        using var stream = new MemoryStream(manifestBytes, writable: false);
        using var xml = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2_000_000 });
        var document = XDocument.Load(xml);
        var identity = document.Descendants().FirstOrDefault(x => x.Name.LocalName == "Identity");
        var application = document.Descendants().FirstOrDefault(x => x.Name.LocalName == "Application"
            && (string?)x.Attribute("Id") == "Microsoft.MicrosoftOfficeHub");
        if ((string?)identity?.Attribute("Name") != "Microsoft.MicrosoftOfficeHub"
            || (string?)identity.Attribute("Version") != version || (string?)identity.Attribute("Publisher") != Publisher
            || (string?)identity.Attribute("ProcessorArchitecture") != "neutral"
            || application is null || (string?)application.Attribute("Executable") != "copilotapp_proxy.exe"
            || !document.Descendants().Any(x => x.Name.LocalName == "AllowExternalContent" && x.Value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)
                || x.Attributes().Any(a => a.Name.LocalName == "AllowExternalContent" && a.Value.Equals("true", StringComparison.OrdinalIgnoreCase)))
            || !document.Descendants().Any(x => x.Name.LocalName == "DesktopApp" && (string?)x.Attribute("AumId") == LegacyAumid)
            || !document.Descendants().Any(x => x.Name.LocalName == "MigrationProgId" && x.Value.Trim() == ProgId)) return null;

        using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var protocol = user.OpenSubKey(@"Software\Classes\" + ProgId + @"\Application", false);
        if (protocol?.GetValue("AppUserModelID") as string != LegacyAumid
            || protocol.GetValue("ApplicationCompany") as string != "Microsoft Corporation") return null;
        using var appPath = machine64.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\copilotapp.exe", false);
        var main = BoundedLocalPath(appPath?.GetValue(null, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);
        var proxy = Path.Combine(root, "copilotapp_proxy.exe");
        var expectedMain = Path.Combine(root, "copilotapp.exe");
        var setup = Path.Combine(root, version, "Installer", "copilot_setup.exe");
        var uninstall = Arp("UninstallString");
        if (main is null || !SamePath(main, expectedMain) || !SamePath(appPath?.GetValue("Path") as string, root)
            || !SamePath(LeadingQuotedPath(uninstall), setup)
            || uninstall is null || !uninstall.Contains("--mscopilot", StringComparison.Ordinal)
            || !uninstall.Contains("--channel=stable", StringComparison.Ordinal)
            || !uninstall.Contains("--system-level", StringComparison.Ordinal)) return null;
        var files = new[] { main, proxy, setup };
        if (!files.All(x => File.Exists(x) && !IsReparse(x) && new FileInfo(x).Length is > 0 and <= 200_000_000)) return null;
        var before = files.Select(Hash).ToArray();
        if (!files.All(x => FileVersionInfo.GetVersionInfo(x).ProductVersion == version && SignedByMicrosoft(x))) return null;
        var after = files.Select(Hash).ToArray();
        if (!before.SequenceEqual(after)) return null;
        token.ThrowIfCancellationRequested();
        var proof = new InstalledInstanceCorrelation("copilot-migration-v1", root, metadataRoot, version, full, legacy,
            Convert.ToHexString(SHA256.HashData(manifestBytes)), after[0], after[1], after[2]);
        return proof.IsBounded ? proof : null;
    }

    private static string? LeadingQuotedPath(string? command)
    {
        if (command is null || !command.StartsWith('"')) return null;
        var end = command.IndexOf('"', 1);
        return end is > 1 and <= 512 ? command[1..end] : null;
    }
    private static string? BoundedLocalPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 512 || !Path.IsPathFullyQualified(path)
            || path.Contains('%') || path.Any(char.IsControl)) return null;
        var normalized = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
        return normalized.Length <= 512 && normalized == path.TrimEnd(Path.DirectorySeparatorChar) ? normalized : null;
    }
    private static bool SamePath(string? a, string? b) => BoundedLocalPath(a) is { } left
        && BoundedLocalPath(b) is { } right && left.Equals(right, StringComparison.OrdinalIgnoreCase);
    private static bool IsReparse(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    private static string Hash(string path) { using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }

    private static bool SignedByMicrosoft(string path)
    {
        // WinVerifyTrust evaluates the Authenticode signature locally with URL
        // retrieval disabled; subject alone is never accepted as a signature.
        var file = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = Marshal.StringToHGlobalUni(path) };
        var filePointer = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
        try
        {
            Marshal.StructureToPtr(file, filePointer, false);
            var data = new TrustData { Size = (uint)Marshal.SizeOf<TrustData>(), UiChoice = 2, UnionChoice = 1,
                File = filePointer, ProviderFlags = 0x1000 };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            if (WinVerifyTrust(IntPtr.Zero, ref action, ref data) != 0) return false;
#pragma warning disable SYSLIB0057 // Extract embedded signer only after WinVerifyTrust validates the file.
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return cert.GetNameInfo(X509NameType.SimpleName, false) == "Microsoft Corporation"
                && cert.SubjectName.Name?.Contains("O=Microsoft Corporation", StringComparison.OrdinalIgnoreCase) == true;
        }
        finally { Marshal.FreeHGlobal(filePointer); Marshal.FreeHGlobal(file.Path); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct TrustFile { public uint Size; public IntPtr Path; public IntPtr Handle; public IntPtr KnownSubject; }
    [StructLayout(LayoutKind.Sequential)] private struct TrustData
    {
        public uint Size; public IntPtr PolicyCallback; public IntPtr SipClient; public uint UiChoice; public uint RevocationChecks;
        public uint UnionChoice; public IntPtr File; public uint StateAction; public IntPtr StateData; public IntPtr Url;
        public uint ProviderFlags; public uint UiContext; public IntPtr SignatureSettings;
    }
    [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
}
