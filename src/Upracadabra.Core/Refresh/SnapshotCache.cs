using Upracadabra.Core.Catalog;
using System.Text.Json;
using Upracadabra.Core.Providers;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.AppUpdates;

namespace Upracadabra.Core.Refresh;

public sealed class SnapshotCache(string directory)
{
    private const int MaxBytes = 8_000_000;
    private const int MaxRows = 10_000;
    private readonly string root = Path.GetFullPath(directory);
    private readonly SemaphoreSlim writes = new(1, 1);
    public string? LastLoadIssue { get; private set; }
    private sealed record Envelope(int Schema, AppSnapshot Snapshot,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        JsonElement? Groups = null);
    private sealed record SavedPair(int Owner, int Member, bool OtherVersion, string OwnerRecord, string MemberRecord);

    public async Task<AppSnapshot?> LoadAsync(CancellationToken cancellationToken)
    {
        LastLoadIssue = null; cancellationToken.ThrowIfCancellationRequested();
        var path = Path.Combine(root, "snapshot.json");
        if (!File.Exists(path)) return null;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 8192, true);
            if (stream.Length > MaxBytes) throw new JsonException("Cache exceeds size limit.");
            var envelope = await JsonSerializer.DeserializeAsync<Envelope>(stream, cancellationToken: cancellationToken);
            if (envelope is null || envelope.Schema != 1 || envelope.Snapshot is null || envelope.Snapshot.Rows is null ||
                envelope.Snapshot.CoverageWarnings is null || envelope.Snapshot.CoverageWarnings.Any(w => w is null) ||
                envelope.Snapshot.Rows.Count > MaxRows ||
                envelope.Snapshot.Rows.Any(x => x?.Installed is null || x.Catalog is null || string.IsNullOrWhiteSpace(x.Installed.Identity) ||
                    x.Installed.Name is null || x.Installed.Publisher is null || x.Installed.Origins is null || x.Installed.ObservedVersions is null ||
                    x.Installed.IdentityEvidence.Distinct().Count() != x.Installed.IdentityEvidence.Count ||
                    x.Installed.InstanceCorrelation is { IsBounded: false } ||
                    x.Catalog.Store is { IsBounded: false } ||
                    x.Catalog.Link is null || x.Catalog.Observations is null || x.Catalog.OfficialPageActions is null || x.Catalog.Observations.Count > 17 || x.Catalog.OfficialPageActions.Count > 17
                    || x.Catalog.Observations.Any(observation => observation?.Binding is null || !ValidBinding(observation.Binding, x.Installed) || !Enum.IsDefined(observation.State) || !Enum.IsDefined(observation.Relation))
                    || x.Catalog.DisplayLatest is { } display && (!ValidBinding(display.Binding, x.Installed) || !Enum.IsDefined(display.State) || !Enum.IsDefined(display.Relation))
                    || x.Catalog.NativeBinding is { } native && !ValidBinding(native, x.Installed)
                    || x.Catalog.OfficialPageActions.Any(action => action?.Binding is null || !ValidBinding(action.Binding, x.Installed) || action.Page is null)
                    || !Enum.IsDefined(x.Status) || !Enum.IsDefined(x.Catalog.Confidence) || !Enum.IsDefined(x.Catalog.Outcome) || !Enum.IsDefined(x.Catalog.Relation)))
                throw new JsonException("Invalid cache schema.");
            // Cached claims retain provenance, but opening links requires a new foreground check.
            var oldStoreNotice = RefreshCoordinator.StoreWarning(envelope.Snapshot.Rows);
            return envelope.Snapshot with {
                StoreList = null,
                SavedGroups = ReadGroups(envelope),
                CoverageWarnings = envelope.Snapshot.CoverageWarnings.Where(w => w != oldStoreNotice &&
                    !w.StartsWith("Desktop Store checks are off for ", StringComparison.Ordinal)).ToArray(),
                Rows = envelope.Snapshot.Rows.Select(x => x with { IsStale = true,
                Status = x.Status is AppStatus.NoNewerCatalogVersion or AppStatus.InstalledNewer ? AppStatus.NotChecked : x.Status,
                Catalog = x.Catalog with { Store = x.Catalog.Store is { } store ? store with { IsCached = true } : null, Latest = x.Catalog.Latest is { } latest ? latest with { InstallerUri = null } : null,
                    Link = new(DownloadKind.Unavailable, null, "Saved result. Select Check now to verify available updates."),
                    Observations = x.Catalog.Observations.Select(observation => observation with { State = ObservationState.Stale }).ToArray(),
                    DisplayLatest = x.Catalog.DisplayLatest is { } display ? display with { State = ObservationState.Stale } : null,
                    OfficialPageActions = [] } }).ToList() };
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or ArgumentException)
        { LastLoadIssue = "Saved inventory could not be loaded. Select Check now to rebuild it."; return null; }
    }

    private static bool ValidBinding(ProviderBinding? binding, InstalledApp app)
    {
        if (binding is null || binding.IdentityEvidence.Distinct().Count() != binding.IdentityEvidence.Count
            || binding.InstanceCorrelation is { IsBounded: false }
            || (binding.BindIdentityEvidence || binding.IndependentIdentity)
                && (binding.InstalledName is null || binding.InstalledPublisher is null)) return false;
        // Office and Python have product-specific channels. Recreate the same
        // local mapping the scanner used, without contacting the provider.
        if (binding.ProviderId == WindowsPublisherReleases.Id)
            return binding.IndependentIdentity && binding.Binds(app)
                && WindowsPublisherReleases.Mapping(app) is { } mapping
                && binding.PackageId == mapping.PackageId && binding.SourceId == mapping.SourceId
                && binding.ReleaseChannel == mapping.NativeChannel;
        return !binding.IndependentIdentity || binding.IdentityEvidence.Count > 0 && binding.ReleaseChannel is "stable" or "esr";
    }

    // Only the pairs actually nested in the last overview are remembered.
    // Bind both endpoints to the saved records, including their versions. An
    // older, damaged or inconsistent layout must never cost us the inventory.
    private static IReadOnlyList<InventoryLink> ReadGroups(Envelope envelope)
    {
        var rows = envelope.Snapshot.Rows;
        if (envelope.Groups is not { ValueKind: JsonValueKind.Array } groups
            || groups.GetArrayLength() >= rows.Count) return [];
        var links = new List<InventoryLink>();
        var children = new HashSet<int>();
        var owners = new HashSet<int>();
        try
        {
            foreach (var element in groups.EnumerateArray())
            {
                if (element.Deserialize<SavedPair>() is not { } pair
                    || (uint)pair.Owner >= rows.Count || (uint)pair.Member >= rows.Count
                    || pair.Owner == pair.Member || !children.Add(pair.Member)
                    || owners.Contains(pair.Member) || children.Contains(pair.Owner)) return [];
                owners.Add(pair.Owner);
                var owner = rows[pair.Owner];
                var member = rows[pair.Member];
                if (owner.IsStale || member.IsStale || member.Installed.InstallerType != "msix"
                    || string.IsNullOrEmpty(member.Installed.PackageFamilyName)
                    || (pair.OtherVersion
                        ? !StringComparer.OrdinalIgnoreCase.Equals(owner.Installed.PackageFamilyName, member.Installed.PackageFamilyName)
                        : owner.Installed.PackageFamilyName is not null)
                    || UpdatePlanningRequest.Fingerprint(owner.Installed) != pair.OwnerRecord
                    || UpdatePlanningRequest.Fingerprint(member.Installed) != pair.MemberRecord) return [];
                links.Add(new(InstalledInstanceKey.For(owner.Installed), InstalledInstanceKey.For(member.Installed), pair.OtherVersion));
            }
        }
        catch (JsonException) { return []; }
        return links;
    }

    public async Task SaveAsync(AppSnapshot snapshot, CancellationToken cancellationToken,
        IReadOnlyList<(int Owner, int Member, bool OtherVersion)>? displayGroups = null)
    {
        await writes.WaitAsync(cancellationToken);
        var temporary = Path.Combine(root, "snapshot-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (snapshot.Rows.Count > MaxRows) throw new IOException("Too many registrations for the saved list.");
            Directory.CreateDirectory(root);
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true))
            {
                // Manual download evidence is live-only. Older readers also understand NotChecked.
                if (snapshot.Rows.Any(row => row.Status == AppStatus.NoNewerDownload))
                    snapshot = snapshot with { Rows = snapshot.Rows.Select(row => row.Status == AppStatus.NoNewerDownload
                        ? row with { Status = AppStatus.NotChecked } : row).ToArray() };
                JsonElement? groups = displayGroups is { Count: > 0 }
                    ? JsonSerializer.SerializeToElement(displayGroups.Select(pair => new SavedPair(
                        pair.Owner, pair.Member, pair.OtherVersion,
                        UpdatePlanningRequest.Fingerprint(snapshot.Rows[pair.Owner].Installed),
                        UpdatePlanningRequest.Fingerprint(snapshot.Rows[pair.Member].Installed))))
                    : null;
                await JsonSerializer.SerializeAsync(stream, new Envelope(1, snapshot, groups), cancellationToken: cancellationToken);
                if (stream.Length > MaxBytes && groups is not null)
                {
                    // A complete inventory takes precedence over its optional display groups.
                    stream.SetLength(0);
                    stream.Position = 0;
                    await JsonSerializer.SerializeAsync(stream, new Envelope(1, snapshot), cancellationToken: cancellationToken);
                }
                if (stream.Length > MaxBytes) throw new IOException("The saved list exceeds the size limit.");
                await stream.FlushAsync(cancellationToken); stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested(); File.Move(temporary, Path.Combine(root, "snapshot.json"), overwrite: true);
            LastLoadIssue = null;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); writes.Release(); }
    }
}
