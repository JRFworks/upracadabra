using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;

namespace Upracadabra.Tests;

public sealed class InstalledArchitectureAndVariantTests
{
    private static ReleaseMetadata Release => new(ManifestResolver.PublicSourceId,"Example.App","1.0","","unknown","exe",null);
    [Theory][InlineData("Intel;1033","x86")][InlineData("x64;1033","x64")][InlineData("Arm64;0","arm64")]
    public void ExactCachedMsiTemplateProvesPackageArchitecture(string template,string expected)
        => Assert.Equal(expected,AppUpdateGuards.ParseMsiArchitecture(template));
    [Theory][InlineData("Intel64;1033")][InlineData("Intel,x64;1033")][InlineData("garbage")]
    public void UnsupportedOrMalformedMsiPlatformCannotSupplyArchitecture(string template)
        => Assert.Null(AppUpdateGuards.ParseMsiArchitecture(template));
    [Theory][InlineData(0x14c,"x86")][InlineData(0x8664,"x64")][InlineData(0xaa64,"arm64")]
    public void ValidRegisteredExecutablePeHeaderProvesBinaryArchitecture(ushort machine,string architecture)
    {var bytes=Pe(machine);Assert.Equal(architecture,AppUpdateGuards.ReadPeArchitecture(bytes));}
    [Fact] public void NonPeOrOutOfBoundsHeadersCannotSupplyArchitecture()
    {Assert.Null(AppUpdateGuards.ReadPeArchitecture(new byte[64]));var bytes=Pe(0x8664);System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x3c),int.MaxValue);Assert.Null(AppUpdateGuards.ReadPeArchitecture(bytes));}
    private static byte[] Pe(ushort machine)
    {var bytes=new byte[256];bytes[0]=0x4d;bytes[1]=0x5a;System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x3c),128);bytes[128]=0x50;bytes[129]=0x45;System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(132),machine);return bytes;}
    [Fact] public void ExactHistoricalProductCodeProvesArchitectureWithoutInventingManifestScope()
        => Assert.Equal("x86",AppUpdateGuards.FindInstalledArchitecture(Release, "installed-x86", "exe", "machine", Manifest()));
    [Fact] public void AmbiguousHistoricalArchitectureDoesNotUseHostPreference()
        => Assert.Null(AppUpdateGuards.FindInstalledArchitecture(Release,"installed-x86","exe","machine",Manifest().Replace("installed-x64","installed-x86")));
    [Fact] public void DifferentHistoricalPackageVersionDoesNotSupplyArchitecture()
        => Assert.Null(AppUpdateGuards.FindInstalledArchitecture(Release with{Version="2.0"},"installed-x86","exe","machine",Manifest()));
    [Fact] public void SelectedArchitectureCannotBorrowProductCodesFromAnotherInstaller()
    {
        var proof=AppUpdateGuards.FindUniqueInstallerProof(Release with{Version="2.0"},"x64","msi","machine","en-US",Manifest("2.0","msi"));
        Assert.NotNull(proof);Assert.Equal(new[]{"installed-x64"},proof.ProductCodes);
    }
    [Fact] public void MultipleLocaleVariantsCannotBeClaimedAsOnePinnedInstaller()
        => Assert.Null(AppUpdateGuards.FindUniqueInstallerProof(Release with{Version="2.0"},"x64","msi","machine","en-US",Manifest("2.0","msi",true)));
    [Fact] public void SoleInstallerWithDifferentLocaleCannotBeBorrowedForInspectorChoice()
        => Assert.Null(AppUpdateGuards.FindUniqueInstallerProof(Release with{Version="2.0"},"x64","msi","machine","fr-FR",Manifest("2.0","msi")));
    private static string Manifest(string version="1.0",string type="burn",bool locales=false) => $"""
        PackageIdentifier: Example.App
        PackageVersion: {version}
        InstallerType: {type}
        Installers:
        - Architecture: x86
          InstallerUrl: https://example.test/x86.exe
          InstallerSha256: {new string('A',64)}
          AppsAndFeaturesEntries:
          - ProductCode: installed-x86
        - Architecture: x64
          InstallerLocale: en-US
          InstallerUrl: https://example.test/x64.exe
          InstallerSha256: {new string('B',64)}
          AppsAndFeaturesEntries:
          - ProductCode: installed-x64
        {(locales?$"- Architecture: x64\n  InstallerLocale: fr-FR\n  InstallerUrl: https://example.test/x64-fr.exe\n  InstallerSha256: {new string('C',64)}\n  ProductCode: another-x64":"")}
        ManifestType: installer
        ManifestVersion: 1.12.0
        """;
}
