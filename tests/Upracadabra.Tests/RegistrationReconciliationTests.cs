using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Store;
using Upracadabra.Platform.Windows;
using Xunit;

namespace Upracadabra.Tests;

public sealed class RegistrationReconciliationTests
{
    private const string Bare = "121a0be4-63bd-531e-acf8-fc3924c7e984";
    private const string Microsoft = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
    private static InstalledApp Registry(RegistryRecord r) => RegistryInventoryParser.Parse(r)!;
    private static InstalledApp WinGet(RegistryRecord record, string version)
    {
        var path = $@"ARP\{(record.Scope == "machine" ? "Machine" : "User")}\{(record.View == "64" ? "X64" : "X86")}\{record.Key}";
        var code = Registry(record).ProductCode ?? record.Key.ToLowerInvariant();
        return new($"product:{code}:{record.Scope}", record.Name, record.Publisher, version, null, record.Scope, "", ["WinGet installed catalog"])
        {
            CatalogPackageId = path, ProductCode = code, InstallerType = "exe",
            IdentityEvidence = [new("winget-arp", path, record.Name, record.Publisher, version, record.Scope)]
        };
    }

    [Theory]
    [InlineData("Battle.net", "32", "Blizzard Entertainment")]
    [InlineData("Call of Duty", "32", "Blizzard Entertainment")]
    [InlineData("Bitdefender App", "64", "Bitdefender")]
    [InlineData("Example.sdb", "64", "")]
    public void OneUnknownMachineRegistrationRetainsBothRawVersionsWithoutGrantingAuthority(string key, string view, string publisher)
    {
        var r = new RegistryRecord(key, "Example", "", publisher, "machine", view, false);
        var local = WinGet(r, "Unknown");
        var joined = Assert.Single(InventoryReader.Merge([Registry(r), local]));
        Assert.Equal(2, joined.IdentityEvidence.Count);
        Assert.Null(joined.InstalledVersion);
        Assert.True(joined.ConflictingVersions);
        Assert.Equal(new[] { "Unknown", "" }, Assert.Single(InventoryReader.Merge([joined])).ObservedVersions);
        Assert.False(DesktopStorePolicy.IsEligible(joined));
        Assert.Null(IndependentIdentityRules.Resolve(joined).Proof);
        var now = DateTimeOffset.UtcNow;
        var row = AppStatusEvaluator.Evaluate(joined, new(MatchConfidence.High, CheckOutcome.Success,
            new("source", "Example", "2.0", "", "x64", "exe", null), VersionRelation.Greater, now, "fixture"), now);
        Assert.Equal(AppStatus.UnknownVersion, row.Status);
        Assert.False(AppUpdateEligibility.CanReview(row, now));
        foreach (var other in new[] {r with {Name="Different"}, r with {Publisher="Another"},
            r with {Scope="user"}, r with {View=view=="32"?"64":"32"}, r with {Version="1.0"}, r with {Key=key+"2"}})
            Assert.Equal(2, InventoryReader.Merge([local,Registry(other)]).Count);
    }

    private sealed class Trace : IReadOnlyCatalog
    {
        public readonly List<string?> Lookups = [];
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? code, string? family, CancellationToken ct)
        {
            Lookups.Add(code);
            return Task.FromResult<IReadOnlyList<string>>([]);
        }
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string a,string b,string c,CancellationToken ct) => throw new NotSupportedException();
        public VersionRelation CompareVersions(ReleaseMetadata candidate,string installed) => throw new NotSupportedException();
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata release,string scope,string type,CancellationToken ct) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SharedUserGuidStillQueriesOriginalKeyAndKeepsEachWitness(bool reverse)
    {
        var r = new RegistryRecord(Bare, "Antigravity 2.38.0", "2.38.0", "Google", "user", "64", false);
        var input = new[] {WinGet(r, r.Version!), Registry(r), Registry(r with {View="32"})};
        var owner = Assert.Single(InventoryReader.Merge(reverse ? input.Reverse() : input));
        Assert.Equal(3, owner.IdentityEvidence.Count);
        Assert.True(DesktopStorePolicy.IsEligible(owner));
        var trace = new Trace();
        await new CatalogResolver(trace).ResolveAsync(owner, default);
        Assert.Equal(new[] {owner.ProductCode, Bare}, trace.Lookups);
        Assert.Equal(2, InventoryReader.Merge([input[0], Registry(r with {Key=owner.ProductCode!})]).Count);
        Assert.Equal(2, InventoryReader.Merge([input[0], Registry(r with {Name="Other"})]).Count);
        Assert.Equal(2, InventoryReader.Merge([input[0], input[1], Registry(r with {View="32",InstallLocation=@"C:\Elsewhere"})]).Count);
        var inconsistent = owner with { IdentityEvidence = owner.IdentityEvidence.Select(w =>
            w.View == "32" ? w with {PayloadRoot=@"D:\Other"} : w).ToArray() };
        trace.Lookups.Clear();
        await new CatalogResolver(trace).ResolveAsync(inconsistent, default);
        Assert.Equal(owner.ProductCode, Assert.Single(trace.Lookups));
    }

    [Fact]
    public void ExactMachineGuidKeepsPublisherMatchWithoutBridgingOtherViews()
    {
        var r = new RegistryRecord("2e801529-9c6a-5917-960e-278558728760", "Upscayl 2.15.0", "2.15.0", "Nayam Amarshe", "machine", "64", false);
        var local = WinGet(r, r.Version!);
        var owner = Assert.Single(InventoryReader.Merge([local, Registry(r)]));
        Assert.Equal("Upscayl.Upscayl", IndependentIdentityRules.Resolve(owner).Proof?.NativePackageId);
        Assert.Equal(2, InventoryReader.Merge([local, Registry(r), Registry(r with {View="32"})]).Count);
        Assert.Equal(2, InventoryReader.Merge([local, Registry(r with {Version="2.14.0"})]).Count);
        Assert.Equal(2, InventoryReader.Merge([local, Registry(r with {Publisher="Other"})]).Count);
    }

    private static InstalledApp Package(string name, string version, bool windows, string arch = "neutral")
    {
        var family = name + "_8wekyb3d8bbwe";
        var full = $"{name}_{version}_{arch}__8wekyb3d8bbwe";
        var key = @"MSIX\" + full;
        return new($"family:{family}:" + (windows ? "user" : ""), name, "Microsoft", version,
            windows ? arch : null, windows ? "user" : null, windows ? null : "", [windows ? "Current-user packages" : "WinGet installed catalog"])
        {
            PackageFamilyName=family, InstallerType="msix", CatalogPackageId=windows ? null : key,
            IdentityEvidence = windows
                ? [new("msix",family,name,"Microsoft",version,"user",PublisherIdentity:Microsoft,FullName:full,Architecture:arch)]
                : [new("winget-msix",key,name,"Microsoft",version,"unknown",FullName:full)]
        };
    }

    private static string Full(InstalledApp app) => app.IdentityEvidence.Single().FullName!;
    private static IReadOnlyList<InventoryLink> Links(string[]? current, params InstalledApp[] apps) =>
        new WindowsInventoryGroups(_ => current, _ => @"C:\Browser", _ => null, @"C:\Profile")
            .Find(apps.ToDictionary(InstalledInstanceKey.For), default);

    [Fact]
    public void OnlyAnOlderUnconfirmedWinGetObservationCanNest()
    {
        var current = Package("Example.App","2.0.0.0",true);
        var old = Package("Example.App","1.0.0.0",false);
        var link = Assert.Single(Links([Full(current)],old,current));
        Assert.True(link.OtherVersion);
        Assert.Equal(InstalledInstanceKey.For(current),link.OwnerKey);
        Assert.Empty(Links(null,old,current));
        Assert.Empty(Links([],old,current));
        Assert.Empty(Links([Full(old)],old,current));
        Assert.Empty(Links([Full(old),Full(current)],old,current));
        foreach (var other in new[] { Package("Example.App","3.0.0.0",false), Package("Example.App","1.0.0.0",false,"x64"),
            Package("Example.App","1.0.0.0",true), old with {Scope="machine"}, old with {IdentityEvidenceIncomplete=true},
            old with {Channel="beta"}, old with {CatalogPackageId="wrong"}, old with {InstalledVersion="0.0.1.0"} })
            Assert.Empty(Links([Full(current)],current,other));
    }

    [Fact]
    public void EdgeRequiresUniqueExactOwnerAndRegisteredRoot()
    {
        var part = Package("Microsoft.MicrosoftEdge.Stable","152.0.4191.53",true);
        var r = new RegistryRecord("Microsoft Edge","Microsoft Edge","150.0.1000.10","Microsoft Corporation","machine","32",false,@"C:\Browser\");
        InstalledApp Owner(RegistryRecord registration) =>
            Assert.Single(InventoryReader.Merge([WinGet(registration,registration.Version!),Registry(registration)]));
        var edge = Owner(r);
        Assert.False(Assert.Single(Links([Full(part)],part,edge)).OtherVersion);
        foreach (var other in new[] {r with {InstallLocation=@"C:\Browser2"},r with {Scope="user"},
            r with {Key="Fake"},r with {Publisher="Other"},r with {View="64"}})
            Assert.Empty(Links([Full(part)],part,Owner(other)));
        Assert.Empty(Links([Full(part)],part,edge, Owner(r with {View="64"})));
        Assert.Empty(Links([Full(part)],part with {IdentityEvidence=[part.IdentityEvidence.Single() with {PublisherIdentity="Other"}]},edge));
    }

    [Fact]
    public void BothPowerToysViewsRetainPublisherCheckAndDistinctHelpers()
    {
        var r = new RegistryRecord(new Guid(Bare).ToString("B").ToUpperInvariant(),"PowerToys (Preview) x64","0.102.3101.0","Microsoft Corporation","user","64",false);
        var owner = Assert.Single(InventoryReader.Merge([WinGet(r,r.Version!),Registry(r),Registry(r with {View="32"})]));
        Assert.Equal("Microsoft.PowerToys", IndependentIdentityRules.Resolve(owner).Proof?.NativePackageId);
        var parts = new[]{"SparseApp","ImageResizerContextMenu","PowerRenameContextMenu","FileLocksmithContextMenu"}
            .Select(s=>Package("Microsoft.PowerToys."+s,r.Version!,true)).ToArray();
        var apps = parts.Append(owner).ToDictionary(InstalledInstanceKey.For);
        var read = new WindowsInventoryGroups(family=>[Full(parts.Single(x=>x.PackageFamilyName==family))],
            _=>@"C:\Profile\PowerToys\WinUI3Apps",_=>null,@"C:\Profile");
        var found=read.Find(apps,default);
        Assert.Equal(4,found.Count);
        Assert.Equal(4,found.Select(x=>x.MemberKey).Distinct().Count());
        Assert.All(found, link=>Assert.Equal(InstalledInstanceKey.For(owner),link.OwnerKey));
        var wrong = owner with {IdentityEvidence=owner.IdentityEvidence.Select(w=>w.View=="32"?w with {Name="Other"}:w).ToArray()};
        Assert.Null(IndependentIdentityRules.Resolve(wrong).Proof);
    }

    private sealed class Scan(params InstalledApp[] input) : IInventoryReader, ICatalogResolver
    {
        public bool Partial;
        public int Checks;
        public Task<InventorySnapshot> ReadAsync(CancellationToken token) =>
            Task.FromResult(new InventorySnapshot(input, Partial ? ["partial"] : [], DateTimeOffset.UtcNow));
        public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken token)
        {
            Interlocked.Increment(ref Checks);
            return Task.FromResult(new CatalogResult(MatchConfidence.None,CheckOutcome.Unmatched,null,
                VersionRelation.Unknown,DateTimeOffset.UtcNow,"fixture"));
        }
    }

    [Fact]
    public async Task OptionalLookupFailureDoesNotInterruptComparison()
    {
        var scan = new Scan(Package("Example.App","2.0.0.0",true),Package("Example.App","1.0.0.0",false));
        var coordinator = new RefreshCoordinator(scan,scan,groupInventory:(_,_)=>throw new UnauthorizedAccessException());
        var result = await coordinator.RefreshAsync(default);
        Assert.Empty(result.InventoryLinks);
        Assert.Equal(2,scan.Checks);
        Assert.Equal(2,result.Rows.Count);
        Assert.Equal(new ScanTally(2,2),coordinator.Tally);
    }

    [Fact]
    public void ActiveOrFailedMembersRemainSeparateAndKeepTheirOwnTarget()
    {
        var app = Package("Example.App","2.0.0.0",true);
        var member = Package("Example.App","1.0.0.0",false);
        var scan = new Scan(app,member);
        var vm = new MainWindowViewModel(new RefreshCoordinator(scan,scan)){ AllApps=true };
        var now = DateTimeOffset.UtcNow;
        var result = new CatalogResult(MatchConfidence.None,CheckOutcome.Unmatched,null,VersionRelation.Unknown,now,"fixture");
        var parent = new AppRow(app,result,AppStatus.Unmatched,false);
        var inactive = new AppRow(member,result,AppStatus.Unmatched,false);
        var links=Links([Full(app)],member,app);
        void Show(AppRow row) => vm.SetSnapshot(new AppSnapshot([parent,row],[],now,now,true){InventoryLinks=links});
        Show(inactive);
        Assert.Single(vm.VisibleApps);
        foreach (var uncertain in new[]{ inactive with { IsStale=true }, inactive with {Status=AppStatus.CheckFailed},
            inactive with {Catalog=result with {IdentityConflict=true}}, inactive with {Catalog=result with {Relation=VersionRelation.Greater}} })
        {
            Show(uncertain);
            Assert.Equal(2,vm.VisibleApps.Count);
        }
        var release=new ReleaseMetadata(ManifestResolver.PublicSourceId,"Example.App","3.0.0.0","","neutral","msix",null){Scope="user"};
        var offer=NativeScanFixture.Available(new AppRow(member,new(MatchConfidence.High, CheckOutcome.Success, release,
            VersionRelation.Greater,now,"fixture"),AppStatus.UpdateAvailable,false));
        Show(offer);
        Assert.Equal(2,vm.VisibleApps.Count);
        var action=Assert.Single(vm.AutomaticUpdateQueue);
        Assert.Equal(member.CatalogPackageId,action.Installed.CatalogPackageId);
        Assert.True(vm.CanApplyUpdate(action));
        Assert.False(vm.CanApplyUpdate(parent));
        vm.ShowSeparateRecords=true;
        Assert.Equal(member.CatalogPackageId,Assert.Single(vm.AutomaticUpdateQueue).Installed.CatalogPackageId);
        vm.ShowSeparateRecords=false;
        Show(inactive);
        Assert.Single(vm.VisibleApps);
        Assert.Empty(vm.AutomaticUpdateQueue);
    }

    [Fact]
    public void ProgressWaitsForTheWholeGroupInAnyCompletionOrder()
    {
        var app = Package("Example.App","2.0.0.0",true);
        var other = Package("Example.App","1.0.0.0",false);
        var activity=new ScanActivity(2,Links([Full(app)],app,other));
        var first=activity.Start(app,default);
        var last=activity.Start(other,default);
        last.Dispose();
        last.Dispose();
        Assert.Equal(new ScanTally(0,1,app.Name),activity.Read());
        Assert.Equal(new ScanTally(1,2,app.Name),activity.Read(separately:true));
        first.Dispose();
        Assert.Equal(new ScanTally(1,1),activity.Read());
        Assert.Equal(new ScanTally(2,2),activity.Read(separately:true));
    }

    [Fact]
    public async Task BothChecksRunAndOnlyTheOverviewGroupsThem()
    {
        var current = Package("Example.App","2.0.0.0",true);
        var older = Package("Example.App","1.0.0.0",false);
        var scan = new Scan(older,current);
        var coordinator = new RefreshCoordinator(scan,scan,groupInventory:(apps,_)=>Links([Full(current)],apps.Values.ToArray()));
        var vm = new MainWindowViewModel(coordinator) { AllApps=true };
        var snapshot = await coordinator.RefreshAsync(default);
        vm.SetSnapshot(snapshot);
        Assert.Equal(2,scan.Checks);
        Assert.Equal(new ScanTally(1,1),coordinator.Tally);
        Assert.Equal(2,vm.RegistrationCount);
        Assert.Equal(1,vm.TotalCount);
        var owner = Assert.Single(vm.VisibleApps);
        Assert.Equal(older.CatalogPackageId,Assert.Single(owner.Related).Row.Installed.CatalogPackageId);
        Assert.Contains("1.0.0.0",RowDetailsFormatter.RelatedText(owner));
        Assert.Contains(Full(older),RowDetailsFormatter.Format(owner));
        vm.SearchText="1.0.0.0";
        Assert.Same(owner,Assert.Single(vm.VisibleApps));
        vm.ShowSeparateRecords=true;
        Assert.Equal(older.CatalogPackageId,Assert.Single(vm.VisibleApps).Installed.CatalogPackageId);
        vm.SearchText="";
        Assert.Equal(2,vm.VisibleApps.Count);
        vm.ShowSeparateRecords=false;
        Assert.Equal(1,vm.TotalCount);
        scan.Partial=true;
        vm.SetSnapshot(await coordinator.RefreshAsync(default));
        Assert.Equal(2,vm.TotalCount);
        Assert.Equal(4,scan.Checks);
        Assert.Equal(2,snapshot.Rows.Count);
        var saved=System.Text.Json.JsonSerializer.Serialize(snapshot);
        Assert.DoesNotContain("InventoryLinks",saved);
        Assert.DoesNotContain("Related",saved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnIndependentStoreOfferAlwaysSurfacesWithItsOwnIdentity(bool older)
    {
        var parent = Package("Example.App","2.0.0.0",true);
        var child = Package(older ? "Example.App" : "Example.Component","1.0.0.0",!older);
        var scan = new Scan(parent,child);
        var coordinator=new RefreshCoordinator(scan,scan,groupInventory:(_,_)=>[new(InstalledInstanceKey.For(parent),InstalledInstanceKey.For(child),older)]);
        var result=await coordinator.RefreshAsync(default);
        var other=result.Rows.Single(x=>x.Installed.InstalledVersion=="1.0.0.0");
        var store=new StoreAssessment(StoreCheckOutcome.UpdateAvailable,StorePreferencePolicy.RuleId,"22608.1401.7.0",
            UpdatePlanningRequest.Fingerprint(other.Installed),StoreIdentityKind.MsixFamily,child.PackageFamilyName!,Full(child),
            child.InstalledVersion!,"user","neutral",DateTimeOffset.UtcNow,"fixture");
        var offer=AppStatusEvaluator.Evaluate(other.Installed,other.Catalog with {Store=store},DateTimeOffset.UtcNow);
        var vm=new MainWindowViewModel(coordinator);
        vm.SetSnapshot(result with {Rows=[result.Rows.Single(x=>x!=other),offer]});
        Assert.Equal(2,vm.TotalCount);
        var shown=Assert.Single(vm.VisibleApps);
        Assert.Equal(Full(child),shown.Catalog.Store!.RegistrationIdentity);
        Assert.True(RowPresentation.OpensStore(shown,DateTimeOffset.UtcNow));
        Assert.Empty(vm.AutomaticUpdateQueue);
        vm.AllApps=true;
        Assert.Equal(2,vm.VisibleApps.Count);
    }
}
