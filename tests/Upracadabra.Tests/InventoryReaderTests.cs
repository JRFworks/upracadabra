using Upracadabra.Core.Inventory;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Upracadabra.Core.AppUpdates;
using Xunit;

namespace Upracadabra.Tests;

public class InventoryReaderTests
{
    [Fact] public void ExactArpRegistrationJoinsNonGuidWinGetIdentity()
    {
        var native = RegistryInventoryParser.Parse(new("CanvasCraft_is1", "CanvasCraft 1.8.2", "1.8.2", "CanvasCraft Team", "machine", "64", false))!;
        var catalog = new InstalledApp("product:canvascraft_is1:machine", "CanvasCraft", "CanvasCraft Team", "1.8.2", null, "machine", "", ["WinGet installed catalog"])
        { ProductCode = "canvascraft_is1", CatalogPackageId = "CanvasCraft.CanvasCraft", InstallerType = "inno",
            IdentityEvidence = [new("winget-arp", "ARP\\Machine\\X64\\CanvasCraft_is1", "CanvasCraft", "CanvasCraft Team", "1.8.2", "machine", "64")] };
        var app = Assert.Single(InventoryReader.Merge([catalog, native]));
        Assert.Equal(catalog.Identity, app.Identity);
        Assert.Equal(2, app.IdentityEvidence.Count);
        Assert.Equal(2, app.Origins.Count);
    }

    [Fact] public void SameScalarArpIdentityKeepsDistinctLocalKeysWhenOneRegistrationIsMissing()
    {
        InstalledApp Local(string view) => new("product:canvascraft_is1:machine", "CanvasCraft", "CanvasCraft Team", "1.8.2", null,
            "machine", "", ["WinGet installed catalog"])
        { ProductCode = "canvascraft_is1", IdentityEvidence = [new("winget-arp", $"ARP\\Machine\\{view}\\CanvasCraft_is1",
            "CanvasCraft", "CanvasCraft Team", "1.8.2", "machine")] };
        var registry = RegistryInventoryParser.Parse(new("CanvasCraft_is1", "CanvasCraft 1.8.2", "1.8.2", "CanvasCraft Team", "machine", "64", false))!;
        var rows = InventoryReader.Merge([Local("X86"), Local("X64"), registry]);
        Assert.Equal(2, rows.Count);
        Assert.Single(rows, x => x.IdentityEvidence.Count == 2 && x.IdentityEvidence.Any(w => w.Key.StartsWith("ARP\\Machine\\X64\\")));
        Assert.Single(rows, x => x.IdentityEvidence.Count == 1 && x.IdentityEvidence[0].Key.StartsWith("ARP\\Machine\\X86\\"));
        Assert.Equal(2, InventoryReader.Merge([Local("X86"), Local("X64"), registry,
            RegistryInventoryParser.Parse(new("CanvasCraft_is1", "CanvasCraft 1.8.2", "1.8.2", "CanvasCraft Team", "machine", "32", false))!]).Count);
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public void SameGuidRegistryViewsKeepTheirExactLocalOwners(bool bothCounterpartsPresent)
    {
        const string code = "{11111111-2222-3333-4444-555555555555}";
        InstalledApp Local(string view) => new($"product:{code}:machine", "Two-view app", "Example", "1.0", null,
            "machine", "", ["WinGet installed catalog"])
        { ProductCode = code, IdentityEvidence = [new("winget-arp", $"ARP\\Machine\\{view}\\{code}",
            "Two-view app", "Example", "1.0", "machine")] };
        InstalledApp Registration(string view) => RegistryInventoryParser.Parse(new(code, "Two-view app", "1.0",
            "Example", "machine", view, false))!;
        var rows = InventoryReader.Merge(bothCounterpartsPresent
            ? [Local("X86"), Local("X64"), Registration("32"), Registration("64")]
            : [Local("X86"), Local("X64"), Registration("64")]);
        Assert.Equal(2, rows.Count);
        var x64 = Assert.Single(rows, x => x.IdentityEvidence.Any(w => w.Kind == "winget-arp" && w.Key.Contains("\\X64\\")));
        Assert.Equal(2, x64.IdentityEvidence.Count);
        Assert.Equal("64", Assert.Single(x64.IdentityEvidence, w => w.Kind == "registry").View);
        var x86 = Assert.Single(rows, x => x.IdentityEvidence.Any(w => w.Kind == "winget-arp" && w.Key.Contains("\\X86\\")));
        Assert.Equal(bothCounterpartsPresent ? 2 : 1, x86.IdentityEvidence.Count);
        if (bothCounterpartsPresent)
            Assert.Equal("32", Assert.Single(x86.IdentityEvidence, w => w.Kind == "registry").View);
    }

    [Fact] public void UniqueGuidRegistrationCorroboratesMsiAndExactWinGetArp()
    {
        const string code = "{11111111-2222-3333-4444-555555555555}";
        var msi = IndependentInventoryBindingTests.KeePass();
        var registry = IndependentInventoryBindingTests.KeePassRegistration();
        var arp = new InstalledApp($"product:{code}:machine", "KeePassXC", "KeePassXC Team", "2.7.10", null,
            "machine", "", ["WinGet installed catalog"])
        { ProductCode = code, IdentityEvidence = [new("winget-arp", $"ARP\\Machine\\X64\\{code}",
            "KeePassXC", "KeePassXC Team", "2.7.10", "machine")] };
        var joined = Assert.Single(InventoryReader.Merge([msi, arp, registry]));
        Assert.Equal(arp.Identity, joined.Identity);
        Assert.Equal(3, joined.IdentityEvidence.Count);
        Assert.Contains(joined.IdentityEvidence, w => w.Kind == "msi");
        Assert.Contains(joined.IdentityEvidence, w => w.Kind == "registry" && w.View == "64");
        Assert.Contains(joined.IdentityEvidence, w => w.Kind == "winget-arp");
        var otherView = RegistryInventoryParser.Parse(new(code, "KeePassXC", "2.7.10", "KeePassXC Team", "machine", "32", false))!;
        var rows = InventoryReader.Merge([msi, arp, registry, otherView]);
        Assert.Equal(3, rows.Count);
        Assert.Single(rows, x => x.IdentityEvidence.Count == 1 && x.IdentityEvidence[0].Kind == "msi");
    }

    [Fact] public void ExactFullMsixRegistrationJoinsUnknownScopeWinGetIdentity()
    {
        const string family = "Microsoft.BingWallpaper_8wekyb3d8bbwe";
        const string full = "Microsoft.BingWallpaper_1.1.468.0_x86__8wekyb3d8bbwe";
        var native = new InstalledApp($"family:{family}:user", "Bing Wallpaper", "Microsoft Corporation", "1.1.468.0", "x86", "user", null, ["Current-user packages"])
        { PackageFamilyName = family, InstallerType = "msix", IdentityEvidence = [new("msix", family, "Microsoft.BingWallpaper", "Microsoft Corporation", "1.1.468.0", "user", FullName: full, Architecture: "x86", PublisherIdentity: "CN=Microsoft Corporation")] };
        var catalog = new InstalledApp("family:microsoft.bingwallpaper_8wekyb3d8bbwe:", "Bing Wallpaper", "Microsoft Corporation", "1.1.468.0", null, null, "", ["WinGet installed catalog"])
        { PackageFamilyName = family.ToLowerInvariant(), CatalogPackageId = "Microsoft.BingWallpaper", InstallerType = "msix",
            IdentityEvidence = [new("winget-msix", $"MSIX\\{full}", "Bing Wallpaper", "Microsoft Corporation", "1.1.468.0", "unknown", FullName: full)] };
        var app = Assert.Single(InventoryReader.Merge([catalog, native]));
        Assert.Equal(catalog.Identity, app.Identity);
        Assert.Equal("user", app.Scope);
        Assert.Equal("x86", app.Architecture);
    }

    [Fact] public void SameScalarMsixFamilyKeepsDistinctFullPackagesWhenOneLocalCounterpartIsMissing()
    {
        const string family = "Microsoft.BingWallpaper_8wekyb3d8bbwe";
        InstalledApp Native(string version) => new($"family:{family}:user", "Bing Wallpaper", "Microsoft Corporation", version,
            "x86", "user", null, ["Current-user packages"])
        { PackageFamilyName = family, IdentityEvidence = [new("msix", family, "Microsoft.BingWallpaper", "Microsoft Corporation",
            version, "user", FullName: $"Microsoft.BingWallpaper_{version}_x86__8wekyb3d8bbwe", Architecture: "x86")] };
        var local = new InstalledApp("family:microsoft.bingwallpaper_8wekyb3d8bbwe:", "Bing Wallpaper", "Microsoft Corporation",
            "1.1.468.0", null, null, "", ["WinGet installed catalog"])
        { PackageFamilyName = family.ToLowerInvariant(), IdentityEvidence = [new("winget-msix",
            "MSIX\\Microsoft.BingWallpaper_1.1.468.0_x86__8wekyb3d8bbwe", "Bing Wallpaper", "Microsoft Corporation", "1.1.468.0",
            "unknown", FullName: "Microsoft.BingWallpaper_1.1.468.0_x86__8wekyb3d8bbwe")] };
        var rows = InventoryReader.Merge([Native("1.1.468.0"), Native("1.1.469.0"), local]);
        Assert.Equal(2, rows.Count);
        Assert.Single(rows, x => x.InstalledVersion == "1.1.468.0" && x.IdentityEvidence.Count == 2);
        Assert.Single(rows, x => x.InstalledVersion == "1.1.469.0" && x.IdentityEvidence.Count == 1);
    }

    [Fact] public void ArpRegistrationNeedsExactViewScopeAndVersion()
    {
        var catalog = new InstalledApp("product:microsoft copilot:machine", "Copilot", "Microsoft Corporation", "155.0.4283.45", null, "machine", "", ["WinGet"])
        { ProductCode = "microsoft copilot", IdentityEvidence = [new("winget-arp", "ARP\\Machine\\X86\\Microsoft Copilot", "Copilot", "Microsoft Corporation", "155.0.4283.45", "machine")] };
        var valid = RegistryInventoryParser.Parse(new("Microsoft Copilot", "Copilot", "155.0.4283.45", "Microsoft Corporation", "machine", "32", false))!;
        Assert.Single(InventoryReader.Merge([valid, catalog]));
        foreach (var wrong in new[] { valid with { Scope = "user" },
                     RegistryInventoryParser.Parse(new("Microsoft Copilot", "Copilot", "155.0.4283.45", "Microsoft Corporation", "machine", "64", false))!,
                     RegistryInventoryParser.Parse(new("Microsoft Copilot", "Copilot", "154.0.4258.62", "Microsoft Corporation", "machine", "32", false))! })
            Assert.Equal(2, InventoryReader.Merge([catalog, wrong]).Count);
        Assert.Equal(3, InventoryReader.Merge([catalog, valid, valid with { Identity = "another-registration" }]).Count);
    }

    [Fact] public void MsixRequiresUniqueFullNameAndCompatibleScopeArchitectureVersion()
    {
        const string family = "Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe";
        const string full = "Microsoft.MicrosoftOfficeHub_155.0.4283.45_neutral__8wekyb3d8bbwe";
        var catalog = new InstalledApp("family:microsoft.microsoftofficehub_8wekyb3d8bbwe:", "Copilot", "Microsoft Corporation", "155.0.4283.45", null, null, "", ["WinGet"])
        { PackageFamilyName = family.ToLowerInvariant(), IdentityEvidence = [new("winget-msix", $"MSIX\\{full}", "Copilot", "Microsoft Corporation", "155.0.4283.45", "unknown", FullName: full)] };
        InstalledApp Native(string fullName, string version = "155.0.4283.45", string architecture = "neutral", string scope = "user") =>
            new($"family:{family}:{scope}", "Copilot", "Microsoft Corporation", version, architecture, scope, null, ["Current-user packages"])
            { PackageFamilyName = family, IdentityEvidence = [new("msix", family, "Microsoft.MicrosoftOfficeHub", "Microsoft Corporation", version, scope,
                PublisherIdentity: "CN=Microsoft Corporation", FullName: fullName, Architecture: architecture)] };
        Assert.Single(InventoryReader.Merge([Native(full), catalog]));
        foreach (var wrong in new[] { Native(full.Replace("155.0.4283.45", "154.0.4258.62")), Native(full, scope: "machine"),
                     Native(full, architecture: "x64"), Native(full, version: "154.0.4258.62") })
            Assert.Equal(2, InventoryReader.Merge([catalog, wrong]).Count);
        Assert.Equal(3, InventoryReader.Merge([catalog, Native(full), Native(full) with { Identity = "second-registration" }]).Count);
    }

    [Fact] public void VerifiedCopilotMigrationGroupsOwnerAndBothPackageAliasesWithoutRetargeting()
    {
        var (arp, registry, office, legacy) = CopilotFixture();
        var officeLocal = new InstalledApp("family:microsoft.microsoftofficehub_8wekyb3d8bbwe:", "Copilot", "Microsoft Corporation", "155.0.4283.45", null, null, "", ["WinGet"])
        { PackageFamilyName = "microsoft.microsoftofficehub_8wekyb3d8bbwe", CatalogPackageId = "Microsoft.365Copilot",
            IdentityEvidence = [new("winget-msix", "MSIX\\Microsoft.MicrosoftOfficeHub_155.0.4283.45_neutral__8wekyb3d8bbwe", "Copilot", "Microsoft Corporation", "155.0.4283.45", "unknown",
                FullName: "Microsoft.MicrosoftOfficeHub_155.0.4283.45_neutral__8wekyb3d8bbwe")] };
        var joined = Assert.Single(InventoryReader.Merge([legacy, officeLocal, office, registry, arp]));
        Assert.Equal(arp.Identity, joined.Identity);
        Assert.Equal("machine", joined.Scope);
        Assert.Equal("microsoft copilot", joined.ProductCode);
        Assert.Null(joined.PackageFamilyName);
        Assert.Null(joined.Architecture);
        Assert.Null(joined.InstallerType);
        Assert.Equal(5, joined.IdentityEvidence.Count);
        Assert.NotNull(joined.InstanceCorrelation);
        Assert.Single(InventoryReader.Merge([joined]));
    }

    [Fact] public void VerifiedCopilotMigrationJoinsOwnerAndOfficeWithoutVisibleLegacyPackage()
    {
        var (arp, registry, office, legacy) = CopilotFixture();
        var joined = Assert.Single(InventoryReader.Merge([arp, registry, office]));
        Assert.Equal(arp.Identity, joined.Identity);
        Assert.Equal("machine", joined.Scope);
        Assert.Equal(3, joined.IdentityEvidence.Count);
        Assert.DoesNotContain(joined.IdentityEvidence, w => w.Key == legacy.PackageFamilyName);
        Assert.Equal(office.InstanceCorrelation, joined.InstanceCorrelation);
        Assert.Null(joined.PackageFamilyName);
        Assert.Single(InventoryReader.Merge([joined]));
        Assert.Equal(3, InventoryReader.Merge([arp, registry, office,
            legacy with { InstalledVersion = "154.0.4258.62" }]).Count);
    }

    [Fact] public void CopilotMigrationRejectsMissingProofOtherRootOrAmbiguousAlias()
    {
        var (arp, registry, office, legacy) = CopilotFixture();
        Assert.Equal(3, InventoryReader.Merge([arp, registry, office with { InstanceCorrelation = null }, legacy]).Count);
        Assert.Equal(3, InventoryReader.Merge([arp, registry, office,
            legacy with { IdentityEvidence = [legacy.IdentityEvidence[0] with { PayloadRoot = @"C:\Other\Copilot" }] }]).Count);
        Assert.Equal(3, InventoryReader.Merge([arp, registry,
            office with { IdentityEvidence = [office.IdentityEvidence[0] with { EntryPoint = @"C:\Other\proxy.exe" }] }, legacy]).Count);
        Assert.Equal(4, InventoryReader.Merge([arp, registry, office, legacy,
            legacy with { Identity = "second-user-package" }]).Count);
    }

    [Fact] public void CopilotDefaultAndBetaAliasChannelsCannotBecomeOneExecutableInstance()
    {
        var (arp, registry, office, legacy) = CopilotFixture();
        var rows = InventoryReader.Merge([arp, registry, office with { Channel = "beta", ObservedChannels = ["beta"] }, legacy]);
        Assert.Equal(3, rows.Count);
        Assert.DoesNotContain(rows, x => x.InstanceCorrelation is not null && x.Scope == "machine");
    }

    [Fact] public void ContradictoryKnownChannelWitnessCannotAuthorizeOrClaimEquality()
    {
        var (arp, registry, _, _) = CopilotFixture();
        var app = Assert.Single(InventoryReader.Merge([arp, registry])) with { ObservedChannels = ["", "beta"] };
        var now = DateTimeOffset.UtcNow;
        var equal = new CatalogResult(MatchConfidence.High, CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId, "Microsoft.Copilot", "155.0.4283.45", "", "x86", "exe", null),
            VersionRelation.Equal, now, "synthetic exact equality");
        var equalRow = AppStatusEvaluator.Evaluate(app, equal, now);
        Assert.NotEqual(AppStatus.NoNewerCatalogVersion, equalRow.Status);
        Assert.False(CatalogStatusPresentation.CanSayUpToDate(equalRow, now));
        Assert.False(CatalogStatusPresentation.CanSayUpToDate(new(app, equal, AppStatus.NoNewerCatalogVersion, false), now));
        var newer = equal with { Relation = VersionRelation.Greater, Latest = equal.Latest! with { Version = "156.0.0.0" } };
        Assert.False(AppUpdateEligibility.CanReview(new(app, newer, AppStatus.UpdateAvailable, false), now));
    }

    [Fact] public void AliasProofAndEntryPointHashesBindReviewAndProvider()
    {
        var (arp, registry, office, legacy) = CopilotFixture();
        var app = Assert.Single(InventoryReader.Merge([arp, registry, office, legacy]));
        var binding = new ProviderBinding("winget", ManifestResolver.PublicSourceId, "Copilot", app.Channel,
            app.Identity, app.Scope, app.Architecture, app.ProductCode, app.PackageFamilyName)
        { InstalledVersion = app.InstalledVersion, BindIdentityEvidence = true, IdentityEvidence = app.IdentityEvidence,
            ObservedChannels = app.ObservedChannels, InstalledName = app.Name, InstalledPublisher = app.Publisher,
            InstanceCorrelation = app.InstanceCorrelation };
        Assert.True(binding.Binds(app));
        var changed = app with { InstanceCorrelation = app.InstanceCorrelation! with { ProxySha256 = new string('E', 64) } };
        Assert.False(binding.Binds(changed));
        var release = new ReleaseMetadata(ManifestResolver.PublicSourceId, "Copilot", "156.0", "", "neutral", "exe", null);
        var row = new AppRow(app, new CatalogResult(MatchConfidence.High, CheckOutcome.Success, release,
            VersionRelation.Greater, DateTimeOffset.UtcNow, "fixture") { NativeBinding = binding }, AppStatus.UpdateAvailable, false);
        var review = new AppUpdateReview(row, "Microsoft Corporation", [], [], false, DateTimeOffset.UtcNow);
        Assert.NotEqual(review.Fingerprint, (review with { Row = row with { Installed = changed } }).Fingerprint);
    }

    private static (InstalledApp Arp, InstalledApp Registry, InstalledApp Office, InstalledApp Legacy) CopilotFixture()
    {
        const string version = "155.0.4283.45";
        const string root = @"C:\Program Files (x86)\Microsoft\Copilot\Application";
        const string officeFamily = "Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe";
        const string legacyFamily = "Microsoft.Copilot_8wekyb3d8bbwe";
        const string officeFull = "Microsoft.MicrosoftOfficeHub_155.0.4283.45_neutral__8wekyb3d8bbwe";
        const string legacyFull = "Microsoft.Copilot_155.0.4283.45_neutral__8wekyb3d8bbwe";
        var proof = new InstalledInstanceCorrelation("copilot-migration-v1", root, @"C:\Program Files\WindowsApps\" + officeFull, version, officeFull, legacyFull,
            new string('A', 64), new string('B', 64), new string('C', 64), new string('D', 64));
        var arp = new InstalledApp("product:microsoft copilot:machine", "Copilot", "Microsoft Corporation", version, null, "machine", "", ["WinGet"])
        { ProductCode = "microsoft copilot", CatalogPackageId = "Microsoft Copilot",
            IdentityEvidence = [new("winget-arp", "ARP\\Machine\\X86\\Microsoft Copilot", "Copilot", "Microsoft Corporation", version, "machine")] };
        var registry = RegistryInventoryParser.Parse(new("Microsoft Copilot", "Copilot", version, "Microsoft Corporation", "machine", "32", false, root))!;
        var office = new InstalledApp($"family:{officeFamily}:user", "Copilot", "Microsoft Corporation", version, "neutral", "user", null, ["Current-user packages"])
        { PackageFamilyName = officeFamily, InstallerType = "msix", InstanceCorrelation = proof,
            IdentityEvidence = [new("msix", officeFamily, "Microsoft.MicrosoftOfficeHub", "Microsoft Corporation", version, "user",
                PublisherIdentity: "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", FullName: officeFull, Architecture: "neutral", PayloadRoot: root,
                EntryPoint: Path.Combine(root, "copilotapp_proxy.exe"), EntryPointOwner: "Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe!Microsoft.MicrosoftOfficeHub")] };
        var legacy = new InstalledApp($"family:{legacyFamily}:user", "Copilot", "Microsoft Corporation", version, "neutral", "user", null, ["Current-user packages"])
        { PackageFamilyName = legacyFamily, InstallerType = "msix",
            IdentityEvidence = [new("msix", legacyFamily, "Microsoft.Copilot", "Microsoft Corporation", version, "user",
                PublisherIdentity: "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US", FullName: legacyFull, Architecture: "neutral", PayloadRoot: root)] };
        return (arp, registry, office, legacy);
    }
    [Theory] [InlineData(null)] [InlineData("")] [InlineData(" \t")]
    public async Task SourceReadPreservesCoherentRawUnknownVersion(string? raw)
    {
        var result = await new InventoryReader([new Source([App("a") with { InstalledVersion = raw }])]).ReadAsync(default);
        var app = Assert.Single(result.Apps);
        Assert.Equal(raw, app.InstalledVersion); Assert.Equal(new[] { raw }, app.ObservedVersions); Assert.False(app.ConflictingVersions);
    }
    [Theory] [InlineData(null, "")] [InlineData("", " ")] [InlineData(null, "1.0")] [InlineData("", "1.0")] [InlineData(" ", "1.0")]
    public void DistinctRawUnknownOrKnownVersionsRemainConflictingAcrossMerges(string? first, string? second)
    {
        var app = Assert.Single(InventoryReader.Merge([App("a") with { InstalledVersion = first }, App("a") with { InstalledVersion = second }]));
        Assert.True(app.ConflictingVersions); Assert.Null(app.InstalledVersion);
        Assert.Equal(new[] { first, second }, app.ObservedVersions);
        var repeated = Assert.Single(InventoryReader.Merge([app]));
        Assert.True(repeated.ConflictingVersions); Assert.Equal(app.ObservedVersions, repeated.ObservedVersions);
    }
    private static InstalledApp App(string id, string version = "1.0", string? architecture = "x64", string scope = "user") => new(id, "Same name", "Publisher", version, architecture, scope, "", ["fixture"]);
    [Fact] public void SameNameDoesNotMergeDifferentIdentities() => Assert.Equal(2, InventoryReader.Merge([App("a"), App("b")]).Count);
    [Fact] public void CorroboratedDuplicatesMergeOrigins() => Assert.Equal(2, Assert.Single(InventoryReader.Merge([App("a"), App("a") with { Origins = ["other"] }])).Origins.Count);
    [Fact] public void ConflictingInstalledVersionsStayUnknown()
    {
        var app = Assert.Single(InventoryReader.Merge([App("a"), App("a", "2.0")]));
        Assert.True(app.ConflictingVersions); Assert.Null(app.InstalledVersion);
    }
    [Fact] public void ConflictingInstalledVersionsRetainTheirRawObservations()
    {
        var app = Assert.Single(InventoryReader.Merge([App("a", "v1.0-custom"), App("a", "v2.0-custom")]));
        Assert.Equal(new[] { "v1.0-custom", "v2.0-custom" }, app.ObservedVersions);
    }
    [Fact] public void ArchitecturesAndScopesRemainSeparate() => Assert.Equal(3, InventoryReader.Merge([App("a"), App("a", architecture: "x86"), App("a", scope: "machine")]).Count);
    [Fact] public void CorroboratedUnknownArchitectureCanMergeWithOneKnownArchitecture()
    {
        var app = Assert.Single(InventoryReader.Merge([App("a", architecture: null), App("a", architecture: "x64")]));
        Assert.Equal("x64", app.Architecture);
    }
    [Fact] public async Task DeniedViewRetainsValidAppsAndCoverage()
    {
        var reader = new InventoryReader([new Source([App("a")]), new Source(null)]);
        var result = await reader.ReadAsync(CancellationToken.None);
        Assert.Single(result.Apps); Assert.Single(result.CoverageWarnings); Assert.False(result.Complete);
    }
    [Fact] public async Task MissingWinGetRetainsFallbackInventory()
    {
        var reader = new InventoryReader([new MissingWinGet(), new Source([App("registry-only")])]);
        var result = await reader.ReadAsync(CancellationToken.None);
        Assert.Equal("registry-only", Assert.Single(result.Apps).Identity); Assert.Single(result.CoverageWarnings);
    }
    private sealed class MissingWinGet : IInventorySource
    { public Task<InventorySnapshot> ReadAsync(CancellationToken ct) => throw new System.Runtime.InteropServices.COMException("Class not registered", unchecked((int)0x80040154)); }
    [Fact] public void DisappearedInstallationDropsItsOldLink()
    {
        var oldIdentity = App("old"); var current = InventoryReader.Merge([App("new")]);
        Assert.DoesNotContain(current, x => x.Identity == oldIdentity.Identity);
        Assert.Null(current[0].CatalogPackageId);
    }
    private sealed class Source(IReadOnlyList<InstalledApp>? apps) : IInventorySource
    {
        public Task<InventorySnapshot> ReadAsync(CancellationToken cancellationToken) => apps is null ? throw new UnauthorizedAccessException() : Task.FromResult(new InventorySnapshot(apps, [], DateTimeOffset.UtcNow));
    }
}
