using System.Text.Json.Nodes;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Refresh;
using Upracadabra.Core.Inventory;
using Xunit;

namespace Upracadabra.Tests;

public sealed class IndependentIdentityCacheTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "Upracadabra-independent-cache-" + Guid.NewGuid().ToString("N"));
    [Theory] [InlineData(null)] [InlineData("")] [InlineData(" \t")]
    public async Task BlankMergedRawVersionAndStrictBindingSurviveCache(string? raw)
    {
        var app = Assert.Single(InventoryReader.Merge(InventoryReader.Merge([IndependentInventoryBindingTests.Notepad(raw)])));
        var result = await IndependentInventoryBindingTests.Resolver().ResolveAsync(app, default); var now = DateTimeOffset.UtcNow;
        var cache = new SnapshotCache(root); await cache.SaveAsync(new([AppStatusEvaluator.Evaluate(app, result, now)], [], now, now, true), default);
        var cached = Assert.Single((await cache.LoadAsync(default))!.Rows);
        Assert.Equal(raw, cached.Installed.InstalledVersion); Assert.Equal(raw, Assert.Single(cached.Installed.IdentityEvidence).Version);
        Assert.Equal("9.0", cached.Catalog.DisplayLatest?.Version); Assert.Equal(raw, cached.Catalog.DisplayLatest!.Binding.InstalledVersion);
        Assert.True(cached.Catalog.DisplayLatest.Binding.Binds(cached.Installed)); Assert.Equal(VersionRelation.Unknown, cached.Catalog.DisplayLatest.Relation);
        Assert.True(cached.IsStale); Assert.Empty(cached.Catalog.OfficialPageActions); Assert.Null(ProviderPagePolicy.GetAction(cached, now));
    }
    private async Task<SnapshotCache> SaveAsync()
    {
        var app = IndependentInventoryBindingTests.Notepad(); var now = DateTimeOffset.UtcNow;
        var result = await IndependentInventoryBindingTests.Resolver().ResolveAsync(app, default);
        var cache = new SnapshotCache(root);
        await cache.SaveAsync(new([AppStatusEvaluator.Evaluate(app, result, now)], [], now, now, true), default);
        return cache;
    }
    [Fact] public async Task RawWitnessAndOriginalBindingRoundTripWithoutActionAuthority()
    {
        var cache = await SaveAsync(); var row = Assert.Single((await cache.LoadAsync(default))!.Rows);
        Assert.Equal(IndependentInventoryBindingTests.Notepad().IdentityEvidence, row.Installed.IdentityEvidence);
        Assert.True(row.Catalog.DisplayLatest!.Binding.Binds(row.Installed)); Assert.True(row.IsStale);
        Assert.Null(row.Installed.Channel); Assert.Null(row.Installed.Architecture); Assert.Empty(row.Catalog.OfficialPageActions);
        Assert.Equal(ObservationState.Stale, row.Catalog.DisplayLatest.State);
        Assert.Null(ProviderPagePolicy.GetAction(row, DateTimeOffset.UtcNow));
    }
    [Theory] [InlineData("null")] [InlineData("duplicate")] [InlineData("oversized")] [InlineData("too-many")]
    public async Task MalformedIdentityWitnessCacheIsRejected(string damage)
    {
        var cache = await SaveAsync(); var path = Path.Combine(root, "snapshot.json");
        var json = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        var app = json["Snapshot"]!["Rows"]![0]!["Installed"]!; var list = app["IdentityEvidence"]!.AsArray();
        if (damage == "null") app["IdentityEvidence"] = null;
        if (damage == "duplicate") list.Add(list[0]!.DeepClone());
        if (damage == "oversized") list[0]!["Key"] = new string('x', 513);
        if (damage == "too-many") for (var i = 0; i < 33; i++) list.Add(list[0]!.DeepClone());
        await File.WriteAllTextAsync(path, json.ToJsonString());
        Assert.Null(await cache.LoadAsync(default)); Assert.NotNull(cache.LastLoadIssue);
    }
    public void Dispose()
    {
        var path = Path.GetFullPath(root);
        if (!path.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(path).StartsWith("Upracadabra-independent-cache-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe cleanup");
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }
}
