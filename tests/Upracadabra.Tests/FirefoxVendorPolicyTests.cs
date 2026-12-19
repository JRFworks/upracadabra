using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public class FirefoxVendorPolicyTests
{
    [Theory][InlineData("missing")][InlineData("beta")][InlineData("esr")][InlineData("user")][InlineData("wrong-root")][InlineData("wrong-publisher")][InlineData("wrong-channel-source")][InlineData("duplicate")][InlineData("stale")][InlineData("spoof-origin")][InlineData("native-newer")]
    public void UnsupportedIdentityOrMetadataCannotOfferVendorExecutor(string fault)
    {
        var row=FirefoxVendorExecutionTests.Row();var app=row.Installed;var obs=row.Catalog.Observations[0];var now=DateTimeOffset.UtcNow;var native=row.Catalog with{VendorTarget=null};
        app=fault switch{"missing"=>app with{FirefoxInstallation=null},"beta"=>app with{Channel="beta"},"esr"=>app with{Name="Firefox ESR"},"user"=>app with{Scope="user"},"wrong-root"=>app with{IdentityEvidence=[app.IdentityEvidence[0] with{PayloadRoot=@"C:\Program Files\Other"}]},"wrong-publisher"=>app with{Publisher="Other"},_=>app};
        obs=fault switch{"wrong-channel-source"=>obs with{Binding=obs.Binding with{ReleaseChannel="beta"}},"stale"=>obs with{CheckedAt=now.AddHours(-7)},"spoof-origin"=>obs with{MetadataUri=new("https://evil.test/firefox_versions.json")},_=>obs};
        if(fault=="native-newer")native=native with{Latest=native.Latest! with{Version="159.0"}};
        Assert.Null(FirefoxVendorPolicy.Select(app,native,fault=="duplicate"?[obs,obs]:[obs],now));
    }
    [Theory][InlineData("158.0b1")][InlineData("158.0esr")][InlineData("../158.0")][InlineData("158.0?x=1")][InlineData("158.0.exe")][InlineData("158.0\n")]
    public void VersionCannotInjectArchivePath(string version)=>Assert.Throws<InvalidOperationException>(()=>FirefoxVendorPolicy.ArtifactUrl(version));
    [Theory][InlineData("pref(\"network.proxy.type\", 0);")][InlineData("// local comment\npref(\"fixture.setting\", \"literal // text\");\n/* comment */")]
    public void AdmitsLiteralCustomConfigurationWithoutEvaluation(string value)=>FirefoxCustomSettings.RequireConfiguration(value);
    [Theory][InlineData("pref(\"app.update.enabled\", false);")][InlineData("lockPref(\"browser.policies.runOncePerModification\", true);")][InlineData("pref(\"fixture\", getenv(\"x\"));")][InlineData("eval(\"pref('a', 1)\");")][InlineData("pref(\"fixture\", 1); Components.classes;")][InlineData("pref(\"fixture\", 1); pref(\"fixture\", 2);")][InlineData("pref(\"general.config.filename\", \"other.cfg\");")]
    public void RejectsDynamicOrAuthorityChangingConfiguration(string value)=>Assert.Throws<InvalidOperationException>(()=>FirefoxCustomSettings.RequireConfiguration(value));
    [Theory][InlineData("../escape.cfg")][InlineData("https://evil.test/config.cfg")][InlineData("nested/config.cfg")][InlineData("other.js")]
    public void RejectsConfigurationPathInjection(string path)=>Assert.Throws<InvalidOperationException>(()=>FirefoxCustomSettings.Bootstrap($"pref(\"general.config.filename\", \"{path}\"); pref(\"general.config.obscure_value\",0);"));
    [Fact]public void AdmitsBoundedBootstrap()=>Assert.Equal("fixture.cfg",FirefoxCustomSettings.Bootstrap("pref(\"general.config.filename\", \"fixture.cfg\"); pref(\"general.config.obscure_value\", 0);"));
    [Theory][InlineData("do-task 308046B0AF4A39CB",true)][InlineData("do-task \"308046B0AF4A39CB\"",true)][InlineData("do-task \"308046B0AF4A39CB\" extra",false)][InlineData("do-task OTHER",false)][InlineData("do-task 308046B0AF4A39CB & evil",false)]
    public void AgentArgumentsRequireExactlyTheOwnedId(string args,bool expected)=>Assert.Equal(expected,FirefoxInstallationReader.ValidAgentArguments(args,"308046B0AF4A39CB"));
    [Fact]public async Task OpenFirefoxPreventsPreparation()
    {var env=new FirefoxVendorExecutionTests.Environment{Open=true};await Assert.ThrowsAsync<InvalidOperationException>(()=>new FirefoxVendorBackend(env,FirefoxVendorExecutionTests.Metadata(new()),null).PrepareAsync(FirefoxVendorExecutionTests.Row(),null,default));Assert.Equal(0,env.Executions);}
    [Theory][InlineData("[Settings]\nACCEPTED_MAR_CHANNEL_IDS=firefox-mozilla-release\naccepted_mar_channel_ids=firefox-mozilla-beta")][InlineData("[Settings]\nACCEPTED_MAR_CHANNEL_IDS=firefox-mozilla-release,firefox-mozilla-beta")][InlineData("[Other]\nACCEPTED_MAR_CHANNEL_IDS=firefox-mozilla-release")]
    public void ContradictoryMarSettingsAreRejected(string text)=>Assert.Throws<InvalidOperationException>(()=>FirefoxCustomSettings.RequireReleaseMar(text));
    [Fact]public void ExactReleaseMarIsAccepted()=>FirefoxCustomSettings.RequireReleaseMar("; comment\n[Settings]\nACCEPTED_MAR_CHANNEL_IDS=firefox-mozilla-release\n");
    [Fact]public async Task NativeBackendRejectsVendorBeforeNativeActivation()
    {var row=FirefoxVendorExecutionTests.Row();await Assert.ThrowsAnyAsync<Exception>(()=>new WinGetAppUpdateBackend().PrepareAsync(row,null,default));}
}
