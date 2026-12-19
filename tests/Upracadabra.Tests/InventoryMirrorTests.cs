using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;

namespace Upracadabra.Tests;

public sealed class InventoryMirrorTests
{
    private static InstalledApp Registered(RegistryRecord record) => RegistryInventoryParser.Parse(record)!;
    private static InstalledApp Arp(RegistryRecord record)
    {
        var path = $@"ARP\{(record.Scope == "machine" ? "Machine" : "User")}\{(record.View == "64" ? "X64" : "X86")}\{record.Key}";
        return new($"product:{record.Key.ToLowerInvariant()}:{record.Scope}",record.Name,record.Publisher,record.Version,
            null,record.Scope,"",["WinGet installed catalog"]) {
                ProductCode=record.Key.ToLowerInvariant(),CatalogPackageId=path,InstallerType="exe",
                IdentityEvidence=[new("winget-arp",path,record.Name,record.Publisher,record.Version,record.Scope)] };
    }

    [Theory]
    [InlineData("Comet","Perplexity Comet","The Comet Authors","64",@"C:\Apps\Comet")]
    [InlineData("Figma Agent","FigmaAgent","Figma, Inc.","64","")]
    [InlineData("Microsoft Visual Studio Code Insiders (User)","{217B4C08-948D-4276-BFBB-BEE930AE5A2C}_is1","Microsoft Corporation","64",@"C:\Code")]
    [InlineData("Other","OtherKey","Publisher","32","")]
    public async Task BothUserViewsAreRetainedOnOneRevalidatableOwner(string name,string key,string publisher,string view,string location)
    {
        var r = new RegistryRecord(key,name,"1.2.3",publisher,"user",view,false,location);
        var first = Registered(r);
        var second = Registered(r with { View = view == "32" ? "64" : "32" });
        var owner = Arp(r);
        var merged = Assert.Single(InventoryReader.Merge([second, owner, first]));
        Assert.Equal(owner.Identity,merged.Identity);
        Assert.Equal(3,merged.IdentityEvidence.Count);
        Assert.Equal(3,merged.Origins.Count);
        Assert.Null(merged.Architecture);
        Assert.Equal(InstalledInstanceKey.For(merged),InstalledInstanceKey.For(Assert.Single(InventoryReader.Merge([first,second,owner]))));
        Assert.Equal(InstalledInstanceKey.For(merged),InstalledInstanceKey.For(Assert.Single(InventoryReader.Merge([merged]))));
        await new NativeProductIdentityGuard((_,_)=>Task.FromResult(merged.IdentityEvidence)).ValidateAsync(merged,"Example.App",default);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>new NativeProductIdentityGuard((_,_)=>Task.FromResult(first.IdentityEvidence))
            .ValidateAsync(merged,"Example.App",default));
    }

    [Fact]
    public void DifferingProductsOrInconclusiveEvidenceRemainVisible()
    {
        var r = new RegistryRecord("Key","Example","1.2.3","Publisher","user","64",false,@"C:\Apps");
        var m = r with {View="32"};
        foreach (var other in new[] { m with { Scope="machine" }, m with { Name="Other" }, m with { Version="1.2.4" },
            m with { Publisher="Other" }, m with { InstallLocation=@"D:\Apps" }, m with { Key="Other" } })
            Assert.Equal(2,InventoryReader.Merge([Arp(r), Registered(r), Registered(other)]).Count);
        Assert.Equal(2,InventoryReader.Merge([Registered(r),Registered(m)]).Count);
        Assert.Equal(2,InventoryReader.Merge([Arp(r),Registered(r),Registered(m) with { IdentityEvidenceIncomplete=true }]).Count);
        Assert.Equal(2,InventoryReader.Merge([Arp(r),Registered(r),Registered(m),Arp(m)]).Count);
        Assert.Equal(3,InventoryReader.Merge([Arp(r),Registered(r),Registered(m),Arp(m with {Version="1.2.4"})]).Count);
        r = r with { Scope="machine" };
        Assert.Equal(2,InventoryReader.Merge([Arp(r),Registered(r),Registered(r with {View="32"})]).Count);
    }
}
