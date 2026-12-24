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
        var vm = new MainWindowViewModel(new RefreshCoordinator(scan,scan)){ AllApps=true, ShowAdditionalApps=true };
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
        vm.UpdatesOnly=true;
        vm.SetSort(AppSortColumn.InstalledVersion, true);
        Assert.True(vm.UpdatesOnly);
        Assert.Equal(member.CatalogPackageId,Assert.Single(vm.VisibleApps).Installed.CatalogPackageId);
        Assert.Equal(member.CatalogPackageId,Assert.Single(vm.AutomaticUpdateQueue).Installed.CatalogPackageId);
        vm.AllApps=true;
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
        first.Dispose();
        Assert.Equal(new ScanTally(1,1),activity.Read());
    }

    [Fact]
    public async Task BothChecksRunAndOnlyTheOverviewGroupsThem()
    {
        var current = Package("Example.App","2.0.0.0",true);
        var older = Package("Example.App","1.0.0.0",false);
        var scan = new Scan(older,current);
        var coordinator = new RefreshCoordinator(scan,scan,groupInventory:(apps,_)=>Links([Full(current)],apps.Values.ToArray()));
        var vm = new MainWindowViewModel(coordinator) { AllApps=true, ShowAdditionalApps=true };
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
        vm.SetSort(AppSortColumn.InstalledVersion, true);
        Assert.True(vm.AllApps);
        Assert.Same(owner,Assert.Single(vm.VisibleApps));
        vm.SearchText="";
        Assert.Single(vm.VisibleApps);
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
    [InlineData("legacy")]
    [InlineData("changed")]
    [InlineData("ambiguous")]
    [InlineData("update")]
    [InlineData("failed")]
    [InlineData("stale")]
    [InlineData("shape")]
    [InlineData("identity")]
    [InlineData("index")]
    [InlineData("self")]
    [InlineData("duplicate")]
    public async Task UnreliableSavedGroupsLeaveEveryRegistrationAccessible(string fault)
    {
        var owner = Package("Example.App","2.0.0.0",true);
        var part = Package("Example.App","1.0.0.0",false);
        var other = Package("Example.Other","1.0.0.0",true);
        var scan = new Scan(owner,part,other);
        var dir = System.IO.Directory.CreateTempSubdirectory("upr-layout-");
        try
        {
            var live = new MainWindowViewModel(new RefreshCoordinator(scan,scan,
                groupInventory:(apps,_)=>Links([Full(owner)],apps.Values.ToArray())),new SnapshotCache(dir.FullName));
            await live.InitializeAsync();
            Assert.Equal(2,live.TotalCount);
            new ScanPreferences(dir.FullName).Save(new(AtStartup:false));
            var path = System.IO.Path.Combine(dir.FullName,"snapshot.json");
            var data = System.Text.Json.Nodes.JsonNode.Parse(await System.IO.File.ReadAllTextAsync(path))!.AsObject();
            var pair = data["Groups"]!.AsArray()[0]!;
            var rows = data["Snapshot"]!["Rows"]!.AsArray();
            var member = rows[pair["Member"]!.GetValue<int>()]!;
            switch(fault)
            {
                case "legacy": data.Remove("Groups"); break;
                case "changed": member["Installed"]!["InstalledVersion"]="1.5.0.0"; break;
                case "ambiguous": member["Status"]=(int)AppStatus.Ambiguous; break;
                case "update": member["Status"]=(int)AppStatus.UpdateAvailable; break;
                case "failed": member["Status"]=(int)AppStatus.CheckFailed; break;
                case "stale": member["IsStale"]=true; break;
                case "shape": pair["Owner"]="bad"; break;
                case "identity": pair["MemberRecord"]="bad"; break;
                case "index": pair["Member"]=-1; break;
                case "self": pair["Member"]=pair["Owner"]!.GetValue<int>(); break;
                case "duplicate": data["Groups"]!.AsArray().Add(pair.DeepClone()); break;
            }
            await System.IO.File.WriteAllTextAsync(path,data.ToJsonString());
            var cache = new SnapshotCache(dir.FullName);
            var source = new RefreshCoordinator(scan,scan,preferences:new ScanPreferences(dir.FullName));
            var saved = new MainWindowViewModel(source,cache);
            await saved.InitializeAsync();
            Assert.Null(cache.LastLoadIssue);
            Assert.Empty(source.CommittedSnapshot!.InventoryLinks);
            Assert.Equal(3,scan.Checks);
            Assert.True(saved.ShowingSavedList);
            Assert.Equal(3,saved.TotalCount);
            Assert.Equal(3,saved.VisibleApps.Count);
            Assert.All(saved.VisibleApps,row=>Assert.Empty(row.Related));
            Assert.Empty(saved.AutomaticUpdateQueue);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SavedListKeepsDisplayGroupsWithoutNewLookupsOrUpdateAuthority(bool earlier)
    {
        var part = earlier ? Package("Example.App","1.0.0.0",false)
            : Package("Microsoft.MicrosoftEdge.Stable","152.0.4191.53",true);
        var r = new RegistryRecord("Microsoft Edge","Microsoft Edge","150.0.1000.10","Microsoft Corporation","machine","32",false,@"C:\Browser\");
        var owner = earlier ? Package("Example.App","2.0.0.0",true)
            : Assert.Single(InventoryReader.Merge([WinGet(r,r.Version!),Registry(r)]));
        var names = new[] { Full(earlier ? owner : part) };
        var scan = new Scan(part,owner);
        var lookups = 0;
        var dir = System.IO.Directory.CreateTempSubdirectory("upr-saved-");
        try
        {
            MainWindowViewModel Open() => new(new RefreshCoordinator(scan,scan,
                preferences:new ScanPreferences(dir.FullName), groupInventory:(apps,_) =>
                {
                    lookups++;
                    return Links(names,apps.Values.ToArray());
                }),new SnapshotCache(dir.FullName));
            var live = Open();
            await live.InitializeAsync();
            Assert.Equal(1,live.TotalCount);
            Assert.Equal(2,live.RegistrationCount);
            Assert.True(live.TrySaveOptions(live.Options with { AtStartup=false }));
            var saved = Open();
            await saved.InitializeAsync();
            Assert.Equal(2,scan.Checks);
            Assert.Equal(1,lookups);
            Assert.Equal(2,saved.RegistrationCount);
            Assert.Equal(live.TotalCount,saved.TotalCount);
            Assert.Equal("Saved apps 1",saved.AppsTabName);
            Assert.True(saved.ShowingSavedList);
            Assert.Empty(saved.AutomaticUpdateQueue);
            Assert.Empty(saved.DetectedUpdates);
            saved.SearchText=part.InstalledVersion!;
            var top = Assert.Single(saved.VisibleApps);
            Assert.Equal(owner.Name,top.Installed.Name);
            Assert.True(top.IsStale);
            var related = Assert.Single(top.Related);
            Assert.Equal(earlier,related.OtherVersion);
            Assert.True(related.Row.IsStale);
            Assert.False(saved.CanApplyUpdate(related.Row));
            Assert.Equal(part.InstalledVersion,related.Row.Installed.InstalledVersion);
            // Windows no longer confirms the association. A fresh scan still
            // checks and shows both installations independently.
            names=[];
            saved.SearchText="";
            await saved.RefreshAsync();
            Assert.Equal(4,scan.Checks);
            Assert.Equal(2,lookups);
            Assert.Equal(2,saved.TotalCount);
            saved.ShowAdditionalApps=true;
            Assert.Equal(2,saved.VisibleApps.Count);
            Assert.All(saved.VisibleApps,row=>Assert.Empty(row.Related));
            var again = Open();
            await again.InitializeAsync();
            Assert.Equal(2,again.TotalCount);
            Assert.Equal(4,scan.Checks);
        }
        finally { dir.Delete(true); }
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
        Assert.True(RowPresentation.OpensStore(Assert.Single(vm.VisibleApps),DateTimeOffset.UtcNow));
        vm.ShowAdditionalApps=true;
        Assert.Equal(2,vm.VisibleApps.Count);
    }
}
