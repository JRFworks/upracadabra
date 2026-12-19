using Upracadabra.Core.Catalog;
using Xunit;

namespace Upracadabra.Tests;

public class ManifestResolverTests
{
    private const string Yaml = """
        PackageIdentifier: Example.App
        PackageVersion: '1.10'
        InstallerType: inno
        Scope: user
        Installers:
          - Architecture: x64
            InstallerUrl: https://example.invalid/x64.exe
            InstallerSha256: aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa
          - Architecture: x86
            InstallerUrl: https://example.invalid/x86.exe
        ManifestType: installer
        ManifestVersion: 1.12.0
        """;
    private static readonly ReleaseMetadata Selected = new("Microsoft.Winget.Source_8wekyb3d8bbwe", "Example.App", "1.10", "", "x86", "inno", null) { Scope = "user", IsApplicable = true };

    [Fact] public void ExactArchitectureAndInheritedTypeAreBound() =>
        Assert.Equal("https://example.invalid/x86.exe", ManifestResolver.Bind(Selected, Yaml)?.InstallerUri?.AbsoluteUri);

    [Fact] public void WrongIdentityVersionScopeOrTypeCannotProduceLink()
    {
        foreach (var wrong in new[] { Selected with { PackageId = "Different.App" }, Selected with { Version = "1.9" },
            Selected with { Scope = "machine" }, Selected with { InstallerType = "msi" }, Selected with { Channel = "beta" },
            Selected with { SourceId = "custom" }, Selected with { IsApplicable = false } })
            Assert.Null(ManifestResolver.Bind(wrong, Yaml));
    }

    [Fact] public void DuplicateMatchingInstallersAreAmbiguous() =>
        Assert.Null(ManifestResolver.Bind(Selected, Yaml.Replace("Architecture: x64", "Architecture: x86")));

    [Fact] public void MissingInstallerProducesNoDirectLink() => Assert.Null(ManifestResolver.Bind(Selected, "PackageIdentifier: Example.App\nPackageVersion: '1.10'\nInstallers: []\nManifestType: installer"));

    [Fact] public void MalformedYamlDoesNotEscapeAsUnhandledError() => Assert.Null(ManifestResolver.Bind(Selected, "[invalid:"));
}
