using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;

public sealed class FrameworkIdentityRegressionTests
{
    [Fact]
    public void ExactVCRedistCollectorAliasesMergeOnceAndRetainRawWitnesses()
    {
        var (native, registry) = Pair("{aaaaaaaa-bbbb-4ccc-8ddd-000000000101}", "14.29.30001.0");
        var row = Assert.Single(InventoryReader.Merge([registry, native]));
        Assert.Equal(native.Identity, row.Identity);
        Assert.Equal(2, row.IdentityEvidence.Count);
        Assert.Contains(row.IdentityEvidence, x => x.Kind == "winget-arp");
        Assert.Contains(row.IdentityEvidence, x => x.Kind == "registry");
        Assert.Null(row.Architecture); // x64 branding / Registry32 is not architecture proof.
    }

    [Fact]
    public void DistinctX86AndNewX64BundlesCannotBeCollapsedByNameOrUpgradeFamily()
    {
        var (oldX64, oldRegistry) = Pair("{aaaaaaaa-bbbb-4ccc-8ddd-000000000101}", "14.29.30001.0");
        var (x86, x86Registry) = Pair("{aaaaaaaa-bbbb-4ccc-8ddd-000000000102}", "14.29.30001.0");
        var (newX64, newRegistry) = Pair("{aaaaaaaa-bbbb-4ccc-8ddd-000000000103}", "14.51.36001.0");
        var rows = InventoryReader.Merge([oldX64, oldRegistry, x86, x86Registry, newX64, newRegistry]);
        Assert.Equal(3, rows.Count);
        Assert.Equal(3, rows.Select(x => x.ProductCode).Distinct().Count());
        Assert.All(rows, x => Assert.Equal(2, x.IdentityEvidence.Count));
    }

    [Fact]
    public void FrameworkFamilyDoesNotEraseDistinctVersionOrArchitectureRegistrations()
    {
        var rows = InventoryReader.Merge(
            from version in new[] { "2.4.0.0", "2.5.1.0" }
            from arch in new[] { "x64", "x86" }
            select Package(version, arch));
        Assert.Equal(4, rows.Count);
        Assert.Equal(4, rows.SelectMany(x => x.IdentityEvidence).Select(x => x.FullName).Distinct().Count());
        Assert.Equal(2, rows.Count(x => x.Architecture == "x64"));
        Assert.Equal(2, rows.Count(x => x.InstalledVersion == "2.5.1.0"));
    }

    private static (InstalledApp Native, InstalledApp Registry) Pair(string key, string version)
    {
        const string name = "Microsoft Visual C++ 2015-2019 Redistributable (x64) - 14.29.30001";
        var code = Guid.Parse(key).ToString("B").ToUpperInvariant();
        var native = new InstalledApp("product:" + code + ":machine", name, "Microsoft Corporation",
            version, null, "machine", "", ["WinGet installed catalog"])
        {
            ProductCode = code, InstallerType = "exe",
            IdentityEvidence = [new("winget-arp", "ARP\\Machine\\X86\\" + key, name,
                "Microsoft Corporation", version, "machine")]
        };
        var registry = RegistryInventoryParser.Parse(new(key, name, version, "Microsoft Corporation",
            "machine", "32", false))!;
        return (native, registry);
    }

    private static InstalledApp Package(string version, string architecture)
    {
        const string name = "Microsoft.WindowsAppRuntime.2";
        const string family = name + "_8wekyb3d8bbwe";
        var full = name + "_" + version + "_" + architecture + "__8wekyb3d8bbwe";
        return new("family:" + family + ":user", name, "Microsoft Corporation", version,
            architecture, "user", "", ["Current-user packages"])
        {
            PackageFamilyName = family, InstallerType = "msix",
            IdentityEvidence = [new("msix", family, name, "Microsoft Corporation", version,
                "user", FullName: full, Architecture: architecture)]
        };
    }
}
