namespace Upracadabra.Core.Updates;

// Only a live scan can attach a result. No installer path, URL, command or
// manifest is taken from inventory, persisted in the cache or queued in a batch.
public sealed record OwnReleaseObservation(string? Version, DateTimeOffset CheckedAt, Guid? OfferToken)
{
    public bool IsFresh(DateTimeOffset now) => now >= CheckedAt && now - CheckedAt <= TimeSpan.FromMinutes(30);
}
