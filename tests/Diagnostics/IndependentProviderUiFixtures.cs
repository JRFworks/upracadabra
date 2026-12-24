using System.IO;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
namespace Upracadabra.App;
// Synthetic diagnostic data only; no OS inventory, transport or update backend.
// Cases after the first four are separate snapshots, never coexisting copies.
internal sealed record IndependentProviderUiCase(string Name, AppRow Row);
internal static class IndependentProviderUiFixtures
{
    internal static async Task<AppRow> FirefoxClientAsync()
    {
        const string key = FirefoxReleaseEvidence.Key, version = "128.10.0", name = "Mozilla Firefox (x64 en-US)";
        var app = new InstalledApp("product:" + key, name, "Mozilla", version, null, "machine", null, ["Fixture"])
        {
            ProductCode = key, InstallerType = "exe",
            IdentityEvidence = [new("registry", key, name, "Mozilla", version, "machine", "64", PayloadRoot: "Fixture")]
        };
        var now = DateTimeOffset.UtcNow;
        var catalog = await new ProviderCatalogResolver(new FixtureCatalog(),
            [new FixtureFeed(MozillaReleaseProvider.Id, new FixtureClock(now))], DefaultMetadataProviders.Mappings)
            .ResolveAsync(app, default);
        return AppStatusEvaluator.Evaluate(app, catalog, now);
    }

    internal static AppRow ResolveClient()
    {
        const string name = "DaVinci Resolve", version = "19.1.20003", publisher = "Blackmagic Design";
        const string key = "{00000001-BEEF-4123-9001-000000000003}", arp = @"ARP\Machine\X64\" + key;
        var app = new InstalledApp("product:" + key, name, publisher, version, null, "machine", null, ["Fixture"])
        {
            ProductCode = key, CatalogPackageId = arp, InstallerType = "msi",
            IdentityEvidence = [new("registry", key, name, publisher, version, "machine", "64"),
                new("winget-arp", arp, name, publisher, version, "machine")]
        };
        app = InventoryReader.Merge([app]).Single();
        var now = DateTimeOffset.UtcNow;
        var page = new Uri("https://www.blackmagicdesign.com/support/family/davinci-resolve-and-fusion");
        var binding = new ProviderBinding(WindowsPublisherReleases.Id, page.Host, WindowsPublisherReleases.Resolve,
            null, app.Identity, app.Scope, null, key, null)
        {
            IndependentIdentity = true, ComparisonSupported = true, ReleaseChannel = "stable",
            InstalledName = name, InstalledVersion = version, InstalledPublisher = publisher, IdentityEvidence = app.IdentityEvidence
        };
        var offer = new ReleaseObservation(binding, "19.1.4", VersionRelation.Greater, ObservationState.Fresh, now, null,
            new("https://www.blackmagicdesign.com/api/support/us/downloads.json"), page, "Synthetic publisher listing");
        var catalog = new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, now, "Fixture")
        {
            DisplayLatest = offer, Observations = [offer], OfficialPageActions = [new(binding, page, now, offer.Evidence)]
        };
        return AppStatusEvaluator.Evaluate(app, catalog, now);
    }

    internal static AppRow PublisherOffer(bool studio)
    {
        var now = DateTimeOffset.UtcNow;
        string name = studio ? "Visual Studio Build Tools 2026" : "NVIDIA App 11.1.2.10";
        string product = studio ? WindowsPublisherReleases.BuildTools : WindowsPublisherReleases.NvidiaApp;
        string vendor = studio ? "Microsoft Corporation" : "NVIDIA Corporation";
        string version = studio ? "18.2.1" : "11.1.2.10";
        string key = studio ? "abcdef01" : "{00000001-BEEF-4123-9001-000000000002}_Display.NvApp";
        string arp = (studio ? @"ARP\Machine\X86\" : @"ARP\Machine\X64\") + key;
        var app = new InstalledApp("product:" + key, name, vendor, version, null, "machine", null, ["Fixture"])
        {
            ProductCode = key, CatalogPackageId = arp, InstallerType = "exe",
            IdentityEvidence = [new("registry", key, name, vendor, version, "machine", studio ? "32" : "64"),
                new("winget-arp", arp, name, vendor, version, "machine")]
        };
        var feed = new Uri(studio ? "https://learn.microsoft.com/en-us/visualstudio/releases/2026/release-history"
            : "https://www.nvidia.com/en-us/software/nvidia-app/");
        var page = studio ? new Uri("https://learn.microsoft.com/en-us/visualstudio/install/update-visual-studio") : feed;
        var binding = new ProviderBinding(WindowsPublisherReleases.Id, feed.Host, product, null, app.Identity,
            app.Scope, null, key, null) { IndependentIdentity = true, ComparisonSupported = true, ReleaseChannel = "stable",
            InstalledName = name, InstalledVersion = version, InstalledPublisher = vendor, IdentityEvidence = app.IdentityEvidence };
        var offer = new ReleaseObservation(binding, studio ? "18.2.3" : "11.1.2.32", VersionRelation.Greater,
            ObservationState.Fresh, now, null, feed, page, "Synthetic publisher listing")
            { LocalSetupVerified = !Core.AppUpdates.UpdateDistribution.IsStore };
        var catalog = new CatalogResult(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, now, "Fixture")
        {
            DisplayLatest = offer, Observations = [offer], OfficialPageActions = [new(binding, page, now, offer.Evidence)]
        };
        return new(app, catalog, AppStatus.UpdateAvailable, false);
    }

    internal static async Task<IReadOnlyList<AppRow>> CreateRowsAsync() => (await CreateCasesAsync()).Select(x => x.Row).ToArray();
    internal static async Task<IReadOnlyList<IndependentProviderUiCase>> CreateCasesAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var notepad = RegistryInventoryParser.Parse(new("Notepad++", "Notepad++ (64-bit x64)", "8.7.9", "Notepad++ Team", "machine", "64", false))!;
        InstalledApp Firefox(bool esr) => RegistryInventoryParser.Parse(new($"Mozilla Firefox 128.10.0{(esr ? " ESR" : "")} (x64 en-US)",
            $"Mozilla Firefox{(esr ? " ESR" : "")} (x64 en-US)", "128.10.0", "Mozilla", "user", "64", false))!;
        const string code = "{11111111-2222-3333-4444-555555555555}";
        var keepass = new InstalledApp("product:" + code, "KeePassXC", "KeePassXC Team", "2.7.10", null, "machine", null, ["Synthetic installed MSI family"])
        { ProductCode = code, InstallerType = "msi", IdentityEvidence = [new("msi", code, "KeePassXC", "KeePassXC Team", "2.7.10", "machine", UpgradeCode: IndependentIdentityRules.KeePassUpgradeCode, ProductState: 5)] };
        async Task<AppRow> Resolve(InstalledApp installed, FixtureCatalog? catalog = null, TimeSpan? age = null)
        {
            var clock = new FixtureClock(now - (age ?? TimeSpan.Zero));
            var result = await new ProviderCatalogResolver(catalog ?? new FixtureCatalog(),
                [new FixtureFeed(MozillaReleaseProvider.Id, clock), new FixtureFeed(GitHubReleaseProvider.Id, clock)], DefaultMetadataProviders.Mappings, clock).ResolveAsync(installed, default);
            return AppStatusEvaluator.Evaluate(installed, result, DateTimeOffset.UtcNow);
        }
        InstalledApp Raw(string? raw) => notepad with { InstalledVersion = raw, ObservedVersions = [raw], IdentityEvidence = [notepad.IdentityEvidence[0] with { Version = raw }] };
        var firefox = Firefox(false);
        var plain = await Resolve(notepad);
        var changed = plain with { Installed = notepad with { Publisher = "Changed fixture publisher" } };
        var conflict = notepad with { IdentityEvidence = [notepad.IdentityEvidence[0], notepad.IdentityEvidence[0] with { Publisher = "Contradictory fixture publisher" }] };
        var rawConflict = InventoryReader.Merge([notepad, Raw(null)]).Single();
        return [new("unmatched-notepad", plain), new("unmatched-esr", await Resolve(Firefox(true))),
            new("unknown-firefox-channel", await Resolve(firefox)), new("unknown-keepass-channel", await Resolve(keepass)),
            new("blank-installed-version", await Resolve(Raw(null))), new("unsupported-installed-version", await Resolve(Raw("version 8.7"))),
            new("partial-native-failure", await Resolve(notepad with { ProductCode = "Notepad++", Channel = "" }, new("Notepad++.Notepad++", fail: true))),
            new("native-target-vendor-reference", await Resolve(firefox with { ProductCode = firefox.IdentityEvidence[0].Key, Channel = "" }, new("Mozilla.Firefox"))),
            new("changed-identity", changed), new("conflicting-identity", await Resolve(conflict)),
            new("raw-version-conflict", await Resolve(rawConflict)), new("stale-reference", await Resolve(firefox, age: TimeSpan.FromHours(7)))];
    }
    private sealed class FixtureClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    private sealed class FixtureFeed(string id, TimeProvider clock) : IReleaseMetadataProvider
    {
        public string ProviderId => id;
        public Task<ReleaseObservation> ObserveAsync(ProviderBinding binding, string? installedVersion, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var mapping = DefaultMetadataProviders.Mappings.Single(x => x.PackageId == binding.PackageId);
            var version = binding.PackageId switch { "firefox-esr" => "140.2.0esr", "firefox-stable" => "141.0", "keepassxreboot/keepassxc" => "2.7.12", _ => "9.0" };
            return Task.FromResult(new ReleaseObservation(binding, version, VersionRelation.Unknown, ObservationState.Fresh, clock.GetUtcNow(), null,
                null, mapping.OfficialPage, "Synthetic release fixture; no HTTP request or installer."));
        }
    }
    private sealed class FixtureCatalog(string? package = null, bool fail = false) : IReadOnlyCatalog
    {
        public DateTimeOffset? SourceUpdatedAt => null;
        // Only the successful correlated fixture models affirmative installed-aware availability.
        public Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp app,string source,string id,CancellationToken token)
        {
            if (package is null || fail) return Task.FromResult<InstalledCopyAssessment?>(null);
            var at=DateTimeOffset.UtcNow;var selected=new ReleaseMetadata(source,id,"130.0","","unknown","unknown",null);
            return Task.FromResult<InstalledCopyAssessment?>(new(InstalledCopyState.Exact,app.Identity,source,id,app.InstalledVersion,app.InstalledVersion,app.InstalledVersion,"Synthetic exact native update")
                {UpdateAssessment=new(Upracadabra.Core.AppUpdates.UpdatePlanningRequest.Fingerprint(app),source,id,app.InstalledVersion!,app.Scope!,app.Channel!,true,selected,NumericReleaseVersion.Compare(selected.Version,app.InstalledVersion),at,at)});
        }
        public Task<IReadOnlyList<string>> FindIdentityAsync(string? productCode, string? packageFamilyName, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>(package is null ? [] : [package]);
        public Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string source, string id, string architecture, CancellationToken token) => fail
            ? Task.FromException<IReadOnlyList<ReleaseMetadata>>(new IOException("Synthetic native metadata failure"))
            : Task.FromResult<IReadOnlyList<ReleaseMetadata>>([new(source, id, "130.0", "", "unknown", "exe", null)]);
        public VersionRelation CompareVersions(ReleaseMetadata release, string version) => NumericReleaseVersion.Compare(release.Version, version);
        public Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata release, string scope, string type, CancellationToken token) => Task.FromResult(release);
    }
}
