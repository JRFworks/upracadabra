using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;

public sealed class NotepadUpgradeTests
{
    private static readonly ReleaseMetadata Target = new(ManifestResolver.PublicSourceId, "Notepad++.Notepad++",
        "8.9.9.1", "", "unknown", "unknown", null);
    private static InstalledApp Copy => IndependentInventoryBindingTests.Notepad("8.9.9") with
    {
        CatalogPackageId = @"ARP\Machine\X64\Notepad++", InstallerType = "exe", Channel = "", ProductCode = "Notepad++"
    };
    private const string Header = "PackageIdentifier: Notepad++.Notepad++\nPackageVersion: 8.9.9.1\nManifestType: installer\nInstallers:\n";
    private const string Candidate = """
        - Architecture: x64
          InstallerType: nullsoft
          Scope: machine
          InstallerUrl: https://github.com/notepad-plus-plus/notepad-plus-plus/releases/download/v8.9.9.1/npp.8.9.9.1.Installer.x64.exe
          InstallerSha256: CE3267F5C4E7E42F847E00F4B20234DA6150647203033CDDE34A69593EFC3152
          UpgradeBehavior: install
          ProductCode: Notepad++
          ElevationRequirement: elevatesSelf
        """ + "\n";

    [Fact]
    public void OnlyReviewedInstallerAndIndependentlyProvenEditionQualify()
    {
        static bool Approved(InstalledApp copy, string? architecture = "x64") =>
            AppUpdateGuards.IsReviewedNotepadUpgrade(copy, Target, architecture, Header + Candidate);
        Assert.True(Approved(Copy));
        Assert.False(Approved(Copy, null));
        Assert.False(Approved(Copy, "x86"));
        Assert.False(Approved(Copy with { Scope = "user" }));
        Assert.False(Approved(Copy with { Publisher = "Example" }));
        Assert.False(Approved(Copy with { InstallerType = "msi" }));
        Assert.False(Approved(Copy with { IdentityEvidence = [] }));
        Assert.False(Approved(Copy with { IdentityEvidenceIncomplete = true }));
        Assert.False(Approved(Copy with { InstalledVersion = "8.9.8" }));
    }

    [Fact]
    public void AnotherArchitectureOrACommentCannotLendItsHash()
    {
        static bool Approved(string yaml) => AppUpdateGuards.IsReviewedNotepadUpgrade(Copy, Target, "x64", yaml);
        var wrong = Candidate.Replace("CE3267F5", "00112233");
        var other = Candidate.Replace("Architecture: x64", "Architecture: arm64");
        Assert.False(Approved(Header + wrong + other));
        Assert.False(Approved(Header + Candidate + Candidate));
        Assert.False(Approved(Header + Candidate.Replace("elevatesSelf", "elevationRequired")));
        Assert.False(Approved(Header + Candidate.Replace("machine", "user")));
        Assert.False(Approved(Header + Candidate.Replace("v8.9.9.1/", "v8.9.9.2/")));
        Assert.False(Approved(Header + Candidate + "  InstallerSwitches:\n    Silent: /S\n"));
        Assert.False(Approved("InstallerSwitches: {}\n" + Header + Candidate));
    }
}
