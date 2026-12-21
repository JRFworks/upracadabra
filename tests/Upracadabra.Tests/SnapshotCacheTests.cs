using Upracadabra.Core.Refresh;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using System.Text.Json.Nodes;
using Xunit;

namespace Upracadabra.Tests;

public class SnapshotCacheTests : IDisposable
{
    [Fact] public async Task DistinctUnknownAndKnownRawVersionsRemainConflictingAfterCacheAndMerge()
    {
        var app = Snapshot.Rows[0].Installed;
        var merged = Assert.Single(InventoryReader.Merge([app with { InstalledVersion = null }, app with { InstalledVersion = "" }, app]));
        var snapshot = Snapshot with { Rows = [Snapshot.Rows[0] with { Installed = merged }] };
        var cache = new SnapshotCache(directory); await cache.SaveAsync(snapshot, default);
        var restored = Assert.Single(InventoryReader.Merge([Assert.Single((await cache.LoadAsync(default))!.Rows).Installed]));
        Assert.True(restored.ConflictingVersions); Assert.Null(restored.InstalledVersion);
        Assert.Equal(new string?[] { null, "", "1.0" }, restored.ObservedVersions);
    }
    private readonly string directory = Path.Combine(Path.GetTempPath(), "Upracadabra-tests-" + Guid.NewGuid());
    private static AppSnapshot Snapshot => new([new(new("a", "Name", "Publisher", "1.0", "x64", "user", "", ["fixture"]), new(MatchConfidence.None, CheckOutcome.Unmatched, null, VersionRelation.Unknown, DateTimeOffset.UtcNow, "fixture"), AppStatus.Unmatched, false)], [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true);
    [Fact] public async Task CorruptCacheReturnsNoSnapshot()
    { Directory.CreateDirectory(directory); await File.WriteAllTextAsync(Path.Combine(directory, "snapshot.json"), "{broken"); Assert.Null(await new SnapshotCache(directory).LoadAsync(CancellationToken.None)); }
    [Fact] public async Task SnapshotRoundTripsWithProvenance()
    { var cache = new SnapshotCache(directory); await cache.SaveAsync(Snapshot, CancellationToken.None); var actual = await cache.LoadAsync(CancellationToken.None); Assert.NotNull(actual); Assert.Equal("a", Assert.Single(actual.Rows).Installed.Identity); }
    [Fact] public async Task CorrelatedWitnessesAndOwnerProofRoundTripAsStale()
    {
        var app = Snapshot.Rows[0].Installed with {
            IdentityEvidence = [new("msix", "Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe", "Microsoft.MicrosoftOfficeHub",
                "Microsoft Corporation", "155.0.4283.45", "user", FullName: "Microsoft.MicrosoftOfficeHub_155.0.4283.45_neutral__8wekyb3d8bbwe",
                PayloadRoot: @"C:\Copilot", Architecture: "neutral")],
            InstanceCorrelation = new("copilot-migration-v1", @"C:\Copilot", @"C:\WindowsApps\OfficeHub", "155.0.4283.45",
                "Microsoft.MicrosoftOfficeHub_155.0.4283.45_neutral__8wekyb3d8bbwe", "Microsoft.Copilot_155.0.4283.45_neutral__8wekyb3d8bbwe",
                new string('A', 64), new string('B', 64), new string('C', 64), new string('D', 64)) };
        var cache = new SnapshotCache(directory);
        await cache.SaveAsync(Snapshot with { Rows = [Snapshot.Rows[0] with { Installed = app }] }, default);
        var loaded = Assert.Single((await cache.LoadAsync(default))!.Rows);
        Assert.True(loaded.IsStale);
        Assert.Equal(app.InstanceCorrelation, loaded.Installed.InstanceCorrelation);
        Assert.Equal(app.IdentityEvidence, loaded.Installed.IdentityEvidence);
    }
    public static IEnumerable<object[]> MissingOwnershipHashes =>
        from binding in new[] { false, true }
        from omitted in new[] { false, true }
        from hash in new[] { "ManifestSha256", "MainSha256", "ProxySha256", "UninstallerSha256" }
        select new object[] { binding, omitted, hash };
    [Theory] [MemberData(nameof(MissingOwnershipHashes))]
    public async Task MissingOwnershipHashRejectsCacheWithRecoveryMessage(bool binding, bool omitted, string hash)
    {
        var proof = new InstalledInstanceCorrelation("copilot-migration-v1", @"C:\Copilot", @"C:\WindowsApps\OfficeHub", "155.0.4283.45",
            "Microsoft.MicrosoftOfficeHub_155.0.4283.45_neutral__8wekyb3d8bbwe", "Microsoft.Copilot_155.0.4283.45_neutral__8wekyb3d8bbwe",
            new string('A', 64), new string('B', 64), new string('C', 64), new string('D', 64));
        var row = Snapshot.Rows[0];
        if (binding) row = row with { Catalog = row.Catalog with { NativeBinding = new ProviderBinding("winget", "fixture", "fixture", "",
            row.Installed.Identity, "user", "x64", null, null) { InstanceCorrelation = proof } } };
        else row = row with { Installed = row.Installed with { InstanceCorrelation = proof } };
        var cache = new SnapshotCache(directory); await cache.SaveAsync(Snapshot with { Rows = [row] }, default);
        var path = Path.Combine(directory, "snapshot.json"); var json = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        var storedRow = json["Snapshot"]!["Rows"]![0]!;
        var correlation = (binding ? storedRow["Catalog"]!["NativeBinding"]! : storedRow["Installed"]!)["InstanceCorrelation"]!.AsObject();
        if (omitted) correlation.Remove(hash); else correlation[hash] = null;
        await File.WriteAllTextAsync(path, json.ToJsonString());
        Assert.Null(await cache.LoadAsync(default));
        Assert.Equal("Saved inventory could not be loaded. Select Check now to rebuild it.", cache.LastLoadIssue);
    }
    [Fact] public async Task StructurallyInvalidCacheReturnsNoSnapshot()
    {
        var cache = new SnapshotCache(directory); var invalid = Snapshot with { Rows = [Snapshot.Rows[0] with { Installed = Snapshot.Rows[0].Installed with { Name = null! } }] };
        await cache.SaveAsync(invalid, CancellationToken.None); Assert.Null(await cache.LoadAsync(CancellationToken.None));
    }
    [Fact] public async Task CancelledWriteRetainsPrecedingSnapshot()
    {
        var cache = new SnapshotCache(directory); await cache.SaveAsync(Snapshot, CancellationToken.None);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.SaveAsync(Snapshot with { Rows = [] }, cancelled.Token));
        Assert.Single((await cache.LoadAsync(CancellationToken.None))!.Rows);
    }
    [Fact] public async Task UncommittedTemporaryFileCannotReplaceSnapshot()
    { var cache = new SnapshotCache(directory); await cache.SaveAsync(Snapshot, CancellationToken.None); await File.WriteAllTextAsync(Path.Combine(directory, "snapshot.json.tmp"), "bad"); Assert.NotNull(await cache.LoadAsync(CancellationToken.None)); }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnreadableSizeNeverReplacesTheLastGoodInventory(bool tooManyRows)
    {
        var cache = new SnapshotCache(directory);
        var initial = Snapshot;
        await cache.SaveAsync(initial,default);
        var large = tooManyRows
            ? initial with { Rows = Enumerable.Repeat(initial.Rows.Single(),10_001).ToArray() }
            : initial with { CoverageWarnings = [new string('x',8_000_000)] };
        await Assert.ThrowsAsync<IOException>(()=>cache.SaveAsync(large,default));
        var restored = await cache.LoadAsync(default);
        Assert.Equal(initial.CompletedAt,restored!.CompletedAt);
        Assert.Single(restored.Rows);
        Assert.Single(Directory.GetFiles(directory));
        Assert.Null(cache.LastLoadIssue);
    }
    [Fact]
    public async Task OptionalLayoutCannotPushAReadableInventoryOverTheLimit()
    {
        var cache = new SnapshotCache(directory);
        var initial = Snapshot;
        var owner = initial.Rows.Single();
        var member = owner with { Installed = owner.Installed with {
            Identity = "member", InstallerType = "msix", PackageFamilyName = "Example_8wekyb3d8bbwe" } };
        var data = initial with { Rows = [owner,member], CoverageWarnings = [""] };
        await cache.SaveAsync(data,default);
        var file = Path.Combine(directory,"snapshot.json");
        var size = checked((int)new FileInfo(file).Length);
        await cache.SaveAsync(data with { CoverageWarnings = [new string('x',8_000_000-size)] },
            default,[(0,1,false)]);
        Assert.Equal(8_000_000,new FileInfo(file).Length);
        var saved = await cache.LoadAsync(default);
        Assert.NotNull(saved);
        Assert.Equal(2,saved.Rows.Count);
        Assert.Empty(saved.SavedGroups);
        Assert.Null(cache.LastLoadIssue);
    }
    public void Dispose()
    {
        var resolved = Path.GetFullPath(directory); var tempRoot = Path.GetFullPath(Path.GetTempPath());
        if (!resolved.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(resolved).StartsWith("Upracadabra-tests-")) throw new InvalidOperationException("Unsafe test cleanup path.");
        if (Directory.Exists(resolved)) Directory.Delete(resolved, true);
    }
}
