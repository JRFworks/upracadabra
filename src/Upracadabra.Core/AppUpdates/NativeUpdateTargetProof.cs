using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Upracadabra.Core.Catalog;
namespace Upracadabra.Core.AppUpdates;
public sealed record NativeUpdateTargetProof(ReleaseMetadata CatalogGreatest, ReleaseMetadata SelectedTarget,
    string InstalledIdentity, string RawInstalledVersion, string MappedInstalledVersion, string Scope,
    bool NativeUpdateAvailable, VersionRelation NativeRelation, DateTimeOffset ObservedAt, DateTimeOffset SourceUpdatedAt)
{
    // Re-sampling time grants no new authority. Every target/provenance fact remains bound.
    public string SemanticFingerprint => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
    { CatalogGreatest = CatalogGreatest with { SourceUpdatedAt = null }, SelectedTarget = SelectedTarget with { SourceUpdatedAt = null }, InstalledIdentity, RawInstalledVersion, MappedInstalledVersion, Scope, NativeUpdateAvailable, NativeRelation }))));
    public bool IsFresh(DateTimeOffset now) => ObservedAt <= now.AddMinutes(1) && now - ObservedAt <= TimeSpan.FromMinutes(5)
        && SourceUpdatedAt <= now.AddMinutes(1) && now - SourceUpdatedAt <= TimeSpan.FromHours(24);
}
// A proof DTO alone cannot change a target. The registered native producer must
// consume its private, one-use issuance for that original input and returned review.
public interface IInitialNativeTargetIssuer
{
    bool TryConsumeInitialSelection(AppRow original, AppUpdateReview returnedReview);
}
