using System.IO;
using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows;
using Xunit;

namespace Upracadabra.Tests;

public sealed class DesktopLogoTests
{
    private const string Code = "{12345678-ABCD-4876-9000-0123456789AB}";
    private static AppRow Example(string scope = "machine", string key = Code)
    {
        var arp = $@"ARP\{(scope == "machine" ? "Machine" : "User")}\X64\{key}";
        var app = new InstalledApp("sample", "Editor", "Example", "1.2", null, scope, null, ["fixture"])
        {
            ProductCode = Code, InstallerType = "exe", CatalogPackageId = arp,
            IdentityEvidence = [new("registry", key, "Editor", "Example", "1.2", scope, "64"),
                new("winget-arp", arp, "Editor", "Example", "1.2", scope)]
        };
        return new(app, new(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown,
            DateTimeOffset.UtcNow, "fixture"), AppStatus.Unmatched, false);
    }

    [Fact]
    public void RequiresTheExactLiveRegistrationButAllowsMirroredUserViewsAndNormalizedGuids()
    {
        var row = Example();
        var app = row.Installed;
        var evidence = app.IdentityEvidence;
        Assert.Equal(new DesktopLogoKey(Code, "machine", "64", "Editor", "Example", "1.2"), DesktopLogoKey.For(row));
        Assert.Null(DesktopLogoKey.For(row with { IsStale = true }));
        Assert.Null(DesktopLogoKey.For(row with { Catalog = row.Catalog with { IdentityConflict = true } }));
        foreach (var changed in new[] {
            app with { Publisher = "" }, app with { Scope = "user" }, app with { Name = "Editor Beta" },
            app with { InstalledVersion = "2.0" }, app with { ProductCode = "Other" }, app with { IdentityEvidenceIncomplete = true },
            app with { InstallerType = "msix" }, app with { ObservedVersions = ["1.2", "2.0"] },
            app with { IdentityEvidence = [evidence[1]] },
            app with { IdentityEvidence = [evidence[0], evidence[0] with { View = "32" }] },
            app with { IdentityEvidence = [evidence[0], evidence[1] with { Publisher = "Different" }] },
            app with { IdentityEvidence = [evidence[0], evidence[1] with { Key = "Other" }] },
            app with { IdentityEvidence = [evidence[0] with { Key = @"other\subkey" }], ProductCode = null }
        }) Assert.Null(DesktopLogoKey.For(row with { Installed = changed }));

        var user = Example("user", Guid.Parse(Code).ToString("D"));
        var registration = user.Installed.IdentityEvidence[0];
        Assert.Equal(registration.Key, DesktopLogoKey.For(user)?.Key);
        Assert.Equal(DesktopLogoKey.For(user), DesktopLogoKey.For(user with { Installed = user.Installed with {
            IdentityEvidence = [.. user.Installed.IdentityEvidence, registration with { View = "32" }]
        }}));
    }

    private static string Program => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    [Fact]
    public void ParsesOnlyLocalIconResourcesAndKeepsUserFilesInUserScope()
    {
        var path = Path.Combine(Program, "Example", "Editor.exe");
        Assert.Equal((path, 0), DesktopLogos.Parse(path)!.Value);
        Assert.Equal((path, -204), DesktopLogos.Parse($"\"{path}\", -204")!.Value);
        Assert.Equal(2, DesktopLogos.Parse(Path.ChangeExtension(path, ".dll") + ",2")?.Index);
        Assert.True(DesktopLogos.AllowedRoot(path, false));
        Assert.False(DesktopLogos.AllowedRoot(Program + "-other\\Editor.exe", true));
        var user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Example", "Editor.ico");
        Assert.True(DesktopLogos.AllowedRoot(user, true));
        Assert.False(DesktopLogos.AllowedRoot(user, false));
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer", Code, "CachedIcon");
        Assert.Null(DesktopLogos.Parse(cache));
        Assert.NotNull(DesktopLogos.Parse(cache, true));
        Assert.True(DesktopLogos.IsInstallerIcon(cache, Code.ToLowerInvariant()));
        Assert.False(DesktopLogos.IsInstallerIcon(cache, "{11111111-2222-3333-4444-555555555555}"));
        Assert.False(DesktopLogos.IsInstallerIcon(path, Code));
    }

    [Fact]
    public void RejectsNetworkDeviceAlternateStreamsCommandsTraversalAndMalformedIndexes()
    {
        var path = Path.Combine(Program, "Example", "editor.exe");
        foreach (var raw in new[] {
            path + ",-1", path + ",65536", path + ",alpha", path + ",0,1", $"\"{path}\" /q", path + " --update",
            path + ":payload.ico", path + "\n", path + ".cmd", @"\\example.invalid\folder\editor.exe",
            @"\\?\" + path, @"\\.\NUL.exe", "file://example.invalid/editor.exe", @"%ProgramFiles%\Example\app.exe",
            Program + @"\A\..\B.exe", Program + @"\A.\example.ico", Program + @"\A\NUL.dll", @"..\editor.ico",
            Program + @"\com1.exe", Program + @"\link.lnk", "editor.exe", ""
        }) Assert.Null(DesktopLogos.Parse(raw));
    }

    [Fact]
    public void BundleAndUserIconsRequireTheirRegisteredLocationAndScope()
    {
        var user = DesktopLogoKey.For(Example("user"))!;
        var machine = DesktopLogoKey.For(Example())!;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var file = Path.Combine(local, "Package Cache", Code, "EditorSetup.exe");
        var system = Path.Combine(common, "Package Cache", Code, "EditorSetup.exe");
        Assert.True(DesktopLogos.IsBundleIcon(file, user, file));
        Assert.True(DesktopLogos.IsBundleIcon(system, machine, system));
        Assert.False(DesktopLogos.IsBundleIcon(file, user, file + ".bak"));
        Assert.False(DesktopLogos.IsBundleIcon(file, machine, file));
        Assert.False(DesktopLogos.IsBundleIcon(file, user with { Key = Guid.Empty.ToString("B") }, file));
        Assert.False(DesktopLogos.IsUserInstallIcon(file, user, Path.GetDirectoryName(file)!));
        var root = Path.Combine(local, "Example", "Editor");
        var app = Path.Combine(root, "editor.exe");
        Assert.True(DesktopLogos.IsUserInstallIcon(app, user, root + @"\"));
        Assert.False(DesktopLogos.IsUserInstallIcon(app, machine, root));
        Assert.False(DesktopLogos.IsUserInstallIcon(app, user, local));
        Assert.False(DesktopLogos.IsUserInstallIcon(Path.Combine(local, "Temp", "Example", "app.exe"), user, Path.Combine(local, "Temp", "Example")));
    }

    [Fact]
    public void RuntimeArtworkUsesOnlyReviewedProductNamesAndReleaseSeries()
    {
        Assert.Equal(("sdk", "8.0.100"), DesktopLogos.DotNetProduct("Microsoft .NET SDK 8.0.100 (x64)")!.Value);
        Assert.Equal((@"sharedfx\Microsoft.NETCore.App", "8.0.2"),
            DesktopLogos.DotNetProduct("Microsoft .NET Runtime - 8.0.2 (x64)")!.Value);
        Assert.Equal((@"sharedfx\Microsoft.WindowsDesktop.App", "9.0.8"),
            DesktopLogos.DotNetProduct("Microsoft Windows Desktop Runtime - 9.0.8 (x64)")!.Value);
        foreach (var different in new[] { "Microsoft .NET SDK 8.0.100-preview (x64)", "Microsoft .NET SDK 8.0.1 (x86)",
            "Microsoft .NET SDK 8.0 (x64)", "Other 8.0.1 (x64)", " (x64)", "" })
            Assert.Null(DesktopLogos.DotNetProduct(different));
    }

    [Fact]
    public void InstallerIconRequiresTheExactInstalledMachineProduct()
    {
        var api = new Installer();
        string? Icon(string code = Code, string name = "Editor", string publisher = "Example", string version = "1.2")
            => MsiFamilyInventorySource.MachineIcon(code, name, publisher, version, api);
        Assert.Null(Icon("not-a-guid"));
        Assert.Null(Icon(name: "Editor Preview"));
        Assert.Null(Icon(publisher: "Other"));
        Assert.Null(Icon(version: "1.3"));
        api.State = "1";
        Assert.Null(Icon());
        Assert.Equal(0, api.Icons);
        api.State = "5";
        Assert.Equal("CachedIcon", Icon(Code.ToLowerInvariant()));
        Assert.Equal(1, api.Icons);
    }

    private sealed class Installer : IMsiFamilyApi
    {
        public int Icons;
        public string State = "5";
        public string? RelatedProduct(uint index) => throw new InvalidOperationException();
        public string? ProductProperty(string code, string property)
        {
            Assert.Equal(Code, code);
            if (property == "ProductIcon") { Icons++; return "CachedIcon"; }
            return property switch
            {
                "State" => State, "InstalledProductName" => "Editor", "Publisher" => "Example",
                "VersionString" => "1.2", _ => throw new InvalidOperationException()
            };
        }
    }
}
