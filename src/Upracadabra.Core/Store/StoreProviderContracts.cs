using Upracadabra.Core.Inventory;

namespace Upracadabra.Core.Store;

public sealed record StoreInstalledIdentity(StoreIdentityKind Kind, string QueryIdentity, string RegistrationIdentity,
    string InstalledVersion, string Scope, string Architecture, string DisplayName, string? CatalogSourceId = null,
    string? StorePublisher = null);
public sealed record StoreListSummary(int? Listed, int Matched);
public sealed record StoreListReview(StoreListSummary Summary, IReadOnlyList<Catalog.AppRow> Offers);
public interface IStoreListReader
{
    Task<StoreListReview?> CompareAsync(IReadOnlyList<Catalog.AppRow> rows, CancellationToken token);
}
public interface IStoreInstalledIdentityReader
{
    void Reset(CancellationToken cancellationToken = default) { }
    Task<StoreInstalledIdentity?> ReadAsync(InstalledApp app, CancellationToken cancellationToken);
    Task<bool> IsCurrentAsync(InstalledApp app, StoreInstalledIdentity identity, CancellationToken cancellationToken);
}
public interface IStoreUpdateProvider
{
    void Reset(CancellationToken cancellationToken = default);
    Task<StoreAssessment> CheckAsync(InstalledApp app, CancellationToken cancellationToken);
}
