using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;

namespace Upracadabra.Tests;

public sealed class DesktopUpgradeTests
{
    private const string Git = "Git.Git", Bit = "Bitwarden.Bitwarden", Box = "Oracle.VirtualBox";
    private const string Code = "173a9bac-6f0d-50c4-8202-4744c69d091a";
    private const string Source = ManifestResolver.PublicSourceId;
    private static InstalledApp App(string id, bool arp = true)
    {
        var (key, name, publisher, version, type) = id switch {
            Git => ("Git_is1","Git","The Git Development Community","2.40.0","exe"),
            Bit => (Code,"Bitwarden","Bitwarden Inc.","2025.1.0","exe"),
            _ => ("{AAAAAAAA-BBBB-4CCC-8DDD-000000000104}","Oracle VirtualBox 7.2.2","Oracle and/or its affiliates","7.2.2","msi")
        };
        var reg = RegistryInventoryParser.Parse(new(key,name,version,publisher,"machine","64",false,""))!;
        if (!arp) return reg;
        var code = reg.ProductCode ?? key.ToLowerInvariant();
        string local = $@"ARP\Machine\X64\{key}";
        var owner = new InstalledApp($"product:{code}:machine",name,publisher,version,null,"machine","",["WinGet installed catalog"]) {
            CatalogPackageId = local, ProductCode=code, InstallerType=type,
            IdentityEvidence = [new("winget-arp",local,name,publisher,version,"machine")] };
        return Assert.Single(InventoryReader.Merge([reg,owner]));
    }
    private sealed class Reader(InstalledApp app) : IInventoryReader
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => Task.FromResult(new InventorySnapshot([app],[],DateTimeOffset.UtcNow));
    }
    private sealed class Native(string id) : IReadOnlyCatalog, IInstalledCopyCatalog
    {
        public string Mode = "";
        public int Probes;
        public string Version = id switch { Git => "2.41.1.2", Bit => "2025.2.2", _ => "7.2.4" };
        private ReleaseMetadata Target => new(Source,id,Version,"","unknown","unknown",null) { SourceUpdatedAt = DateTimeOffset.UtcNow };
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? code,string? family,CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<string>>(Mode=="collision" ? [id,"Other.Product"] : code == Code ? [id] : []);
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source,string package,string architecture,CancellationToken ct)
        {
            Assert.Equal(Source,source); Assert.Equal(id,package);
            return Task.FromResult<IReadOnlyList<ReleaseMetadata>>([Target]);
        }
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata r,string scope,string type,CancellationToken ct) => Task.FromResult(r);
        public VersionRelation CompareVersions(ReleaseMetadata r,string installed) => r.Version == installed ? VersionRelation.Equal : VersionRelation.Greater;
        public Task<InstalledCopySearch> FindLocalAsync(InstalledApp app,CancellationToken ct)
        {
            var code = id == Bit ? Code : app.ProductCode!;
            var local = new InstalledCopySnapshot(Mode=="other-local" ? "other" : $@"ARP\Machine\X64\{code}",
                app.InstalledVersion!, "", "machine", app.InstallerType ?? "exe", [code], []);
            return Task.FromResult(new InstalledCopySearch(Mode=="missing" ? [] : [local],Mode=="truncated"));
        }
        public Task<InstalledCopySearch> FindScopedAsync(InstalledApp app,string source,string package,string scope,CancellationToken ct)
        {
            Assert.Equal(id,package); Assert.Equal(Source,source); Assert.Equal("machine",scope);
            var code = id == Bit ? Code : app.ProductCode!;
            var now = DateTimeOffset.UtcNow;
            var selected = Mode=="other-target" ? Target with { PackageId="Other" } : Target;
            var installed = new InstalledCopySnapshot(id,app.InstalledVersion!,"",scope,app.InstallerType!,
                Mode=="other-code" ? ["different"] : [code],[]) {
                UpdateAssessment = new(UpdatePlanningRequest.Fingerprint(app),source,id,app.InstalledVersion!,scope,"",
                    Mode!="pinned",selected,VersionRelation.Greater,now,Mode=="expired" ? now.AddDays(-2) : now)
            };
            return Task.FromResult(new InstalledCopySearch(Mode=="duplicates" ? [installed,installed] : [installed]));
        }
        public async Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp app,string source,string package,CancellationToken ct)
        {
            Probes++;
            return await new InstalledCopyTargeting(this).AssessAsync(app,source,package,ct);
        }
    }
    private static async Task<AppRow> Scan(InstalledApp app,Native native)
    {
        var result = await new ProviderCatalogResolver(native,[],[]).ResolveAsync(app,default);
        return AppStatusEvaluator.Evaluate(app,result,DateTimeOffset.UtcNow);
    }
    [Theory]
    [InlineData(Git)]
    [InlineData(Box)]
    [InlineData(Bit)]
    public async Task ExactScopedDefaultCanBeReviewedButNeverChangesTheOriginalInventory(string id)
    {
        var native = new Native(id);
        var app = App(id);
        var row = await Scan(app,native);
        Assert.Equal(1,native.Probes);
        Assert.True(AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow),row.Catalog.Evidence);
        Assert.Equal("Update",RowPresentation.Status(row,DateTimeOffset.UtcNow));
        Assert.Equal(native.Version,SelectedExecutionTarget.For(row)?.Version);
        Assert.Null(row.Catalog.NativeTargetProof);
        Assert.False(AppUpdateEligibility.CanReview(row with { Installed = app with { Publisher="different" } },DateTimeOffset.UtcNow));
        Assert.False(AppUpdateEligibility.CanReview(row with { Catalog = row.Catalog with { NativeBinding=null } },DateTimeOffset.UtcNow));
        foreach (var mode in new[] {"other-local","other-code","missing","truncated","pinned","other-target","expired","duplicates","collision"})
        {
            var refusal = await Scan(app,new Native(id) { Mode=mode });
            Assert.False(AppUpdateEligibility.CanReview(refusal,DateTimeOffset.UtcNow),mode);
        }
    }
    [Fact]
    public async Task MissingEnumerationNeedsAnExactLiveLocalRegistrationBeforeAnyBitwardenOffer()
    {
        var reg = App(Bit,false);
        var catalog = new Native(Bit);
        Assert.Null(reg.Channel);
        Assert.False(AppUpdateEligibility.CanReview(await Scan(reg,catalog),DateTimeOffset.UtcNow));
        Assert.Equal(Code,DesktopUpgrade.NativeCode(reg));
        var source = new DesktopInventory(new Reader(reg),catalog);
        foreach (var mode in new[] { "other-local","missing","truncated" })
        {
            catalog.Mode = mode;
            Assert.Same(reg,Assert.Single((await source.ReadAsync(default)).Apps));
        }
        catalog.Mode="";
        var app = Assert.Single((await source.ReadAsync(default)).Apps);
        Assert.Equal("",app.Channel);
        Assert.Equal(reg.ProductCode,app.ProductCode);
        Assert.True(AppUpdateEligibility.CanReview(await Scan(app,catalog),DateTimeOffset.UtcNow));
    }
    [Fact]
    public async Task UnsupportedIdentityOrScopeNeverProbesAnIdAndNoSeriesJumpForVirtualBox()
    {
        var git = App(Git);
        foreach (var app in new[] { git with {Publisher="Other"}, git with {Scope="user"}, git with {Channel=null},
            git with {Architecture="x86"}, git with {IdentityEvidenceIncomplete=true}, git with {CatalogPackageId="other"} })
        {
            var native = new Native(Git);
            Assert.False(AppUpdateEligibility.CanReview(await Scan(app,native),DateTimeOffset.UtcNow));
            Assert.Equal(0,native.Probes);
        }
        Assert.False(AppUpdateEligibility.CanReview(await Scan(App(Box),new Native(Box){Version="7.3.0"}),DateTimeOffset.UtcNow));
    }
    [Theory]
    [InlineData(Git,"git")]
    [InlineData(Git,"git-remote-https")]
    [InlineData(Bit,"Bitwarden")]
    [InlineData(Box,"VBoxHeadless")]
    [InlineData(Box,"VirtualBoxVM")]
    [InlineData(Box,"VBoxSVC")]
    public void ActiveApplicationsBlockSilentUpdates(string id,string process)
    {
        Assert.True(DesktopUpgradeGuard.Busy(id,x=>x==process));
        Assert.False(DesktopUpgradeGuard.Busy(id,_=>false));
        Assert.Equal(DesktopUpgrade.Notice(id),AppUpdatePreparationFailure.FromException(
            new DesktopUpgradeBusyException(id),AppUpdatePreparationStage.ManifestBinding).Message);
    }
    [Fact]
    public async Task ChangingVirtualBoxProductCodeRequiresOneVerifiedSuccessorInTheSameFamily()
    {
        var row = await Scan(App(Box),new Native(Box));
        // Post-install verification receives the scoped review, not the generic
        // catalog version visible at scan time.
        row = row with {Catalog=row.Catalog with {Latest=NativeUpdatePolicy.ForNativeSelection(row.Catalog.Latest!,"machine")}};
        var app = row.Installed;
        var before = new MsiUpgradeIdentity(app.ProductCode!,DesktopUpgrade.VirtualBoxFamily,app.Name,app.Publisher,
            app.InstalledVersion!,"x64","machine");
        var current = before with { ProductCode=Guid.NewGuid().ToString("B"),Name="Oracle VirtualBox 7.2.4", Version="7.2.4" };
        var after = new NativeSuccessorObservation(Source,Box,current.ProductCode,new(current.Version,"","machine","x64","msi",true),
            current,1,1,false,false,VersionRelation.Equal,VersionRelation.Greater);
        Assert.True(NativeSuccessorPolicy.Verify(row,before,after));
        var result = NativeUpdateVerification.Complete(row, new("Ok", 0, 0), true, null, VersionRelation.Unknown, null,
            replacement: new(before, after));
        var updated = Upracadabra.App.CompletedInstallation.Project(
            new(row, BatchItemOutcome.Classify(result), result.Message, result) { ConfirmedRow = row }, row);
        Assert.NotNull(updated);
        Assert.Equal(current.Name, updated.Installed.Name);
        Assert.Equal(current.Version, updated.Installed.InstalledVersion);
        Assert.Equal(Guid.Parse(current.ProductCode), Guid.Parse(updated.Installed.ProductCode!));
        Assert.False(AppUpdateEligibility.CanBatch(updated, DateTimeOffset.UtcNow));
        Assert.False(NativeSuccessorPolicy.Verify(row,before,after with { OriginalRegistrationPresent=true }));
        Assert.False(NativeSuccessorPolicy.Verify(row,before,after with { RelatedInstalledProducts=2 }));
        Assert.False(NativeSuccessorPolicy.Verify(row,before,after with { MsiIdentity=current with {Name="Other"} }));
        Assert.False(NativeSuccessorPolicy.Verify(row,before,after with { MsiIdentity=current with {UpgradeCode=Guid.NewGuid().ToString()} }));
    }

    [Theory]
    [InlineData(Git,"2.41.1.2","inno","https://github.com/git-for-windows/git/releases/download/v2.41.1.windows.2/Git-2.41.1.2-64-bit.exe",
        "InstallerSwitches:\n  Silent: /SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART\n  SilentWithProgress: /SP- /SILENT /SUPPRESSMSGBOXES /NORESTART")]
    [InlineData(Bit,"2025.2.2","nullsoft","https://github.com/bitwarden/clients/releases/download/desktop-v2025.2.2/bit-Bitwarden-Installer-2025.2.2.exe",
        "ProductCode: "+Code+"\nInstallerSwitches:\n  Upgrade: --updated\n  Custom: /allusers")]
    [InlineData(Box,"7.2.4","exe","https://download.virtualbox.org/virtualbox/7.2.4/VirtualBox-7.2.4-175303-Win.exe",
        "AppsAndFeaturesEntries:\n- UpgradeCode: '"+DesktopUpgrade.VirtualBoxFamily+"'\nInstallerSwitches:\n  Silent: --silent\n  SilentWithProgress: --silent\n  InstallLocation: --msiparams \"INSTALLDIR=\"<INSTALLPATH>\"\"\n  Custom: -msiparams REBOOT=ReallySuppress")]
    public void ManifestMustIdentifyOneExpectedSilentInstaller(string id,string version,string type,string url,string policy)
    {
        var target = new ReleaseMetadata(Source,id,version,"","unknown","unknown",null);
        var sha = new string('A',64);
        var variant = $"- Architecture: x64\n  Scope: machine\n  InstallerType: {type}\n  InstallerUrl: {url}\n  InstallerSha256: {sha}\n";
        var yaml = $"PackageIdentifier: {id}\nPackageVersion: {version}\nManifestType: installer\nUpgradeBehavior: install\n{policy}\nInstallers:\n{variant}";
        Assert.True(AppUpdateGuards.ReviewedDesktopInstaller(target,yaml));
        foreach(var altered in new[]{yaml+variant, yaml.Replace(url,"https://example.org/file.exe"),yaml.Replace(sha,"bad"),
            yaml.Replace("Scope: machine","Scope: user"),yaml.Replace("Architecture: x64","Architecture: arm64"),
            yaml.Replace("InstallerSwitches:","InstallerSwitches:\n  Unknown: value"),yaml.Replace("UpgradeBehavior: install","UpgradeBehavior: uninstallPrevious"),
            yaml.Replace("InstallerType: "+type,"InstallerType: portable"),yaml.Replace(version,"1.2.3")})
            Assert.False(AppUpdateGuards.ReviewedDesktopInstaller(target,altered));
    }
}
