using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class FirefoxMergedWitnessTests
{
    private static InstalledApp Merged()
    {
        const string key="Mozilla Firefox 145.0.2 (x64 en-US)";
        var registry=FirefoxVendorTests.App() with{FirefoxInstallation=null};
        var native=registry with{ProductCode=key.ToLowerInvariant(),Channel="",IdentityEvidence=[new("winget-arp",@"ARP\Machine\X64\"+key,registry.Name,registry.Publisher,registry.InstalledVersion,"machine")]};
        return InventoryReader.Merge([native,registry]).Single();
    }
    [Fact]public void Actual_merged_native_lowercase_code_and_case_preserved_registry_key_are_same_registration()
    {var app=Merged();Assert.Equal("",app.Channel);Assert.Equal("mozilla firefox 145.0.2 (x64 en-us)",app.ProductCode);Assert.Equal(2,app.IdentityEvidence.Count);var witness=FirefoxInstallationReader.RequireRegistrationWitnesses(app);Assert.Equal("Mozilla Firefox 145.0.2 (x64 en-US)",witness.Key);Assert.Equal("",app.Channel);}
    [Theory][InlineData("code")][InlineData("version")][InlineData("native-key")][InlineData("publisher")][InlineData("scope")][InlineData("view")][InlineData("channel")][InlineData("architecture")][InlineData("duplicate")]
    public void Case_semantics_cannot_admit_other_registration_or_conflicting_witness(string fault)
    {
        var app=Merged();var registry=app.IdentityEvidence.Single(x=>x.Kind=="registry");var native=app.IdentityEvidence.Single(x=>x.Kind=="winget-arp");
        app=fault switch{
            "code"=>app with{ProductCode="Mozilla Firefox 145.0.3 (x64 en-US)"},
            "version"=>app with{InstalledVersion="145.0.3"},
            "native-key"=>app with{IdentityEvidence=[registry,native with{Key=@"ARP\Machine\X64\different"}]},
            "publisher"=>app with{IdentityEvidence=[registry,native with{Publisher="Other"}]},
            "scope"=>app with{Scope="user"},
            "view"=>app with{IdentityEvidence=[registry with{View="32"},native]},
            "channel"=>app with{Channel="beta"},
            "architecture"=>app with{Architecture="arm64"},
            _=>app with{IdentityEvidence=[registry,registry,native]}};
        Assert.Throws<InvalidOperationException>(()=>FirefoxInstallationReader.RequireRegistrationWitnesses(app));
    }
}
