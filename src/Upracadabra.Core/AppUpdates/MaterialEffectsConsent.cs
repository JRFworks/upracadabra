using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Upracadabra.Core.Inventory;
namespace Upracadabra.Core.AppUpdates;

// Adapter content is immutable; the renderer captures the exact issued object it displayed.
public sealed record MaterialEffectsDescription(string Identity, string Summary, string Details, string Installation);
public sealed record DisplayedEffectsConsent(AppUpdateReview DisplayedReview, string EffectsDigest);
public sealed record MaterialEffectsGrant(Guid ConfirmationId, string ReviewFingerprint, string EffectsDigest, string QueueFingerprint, string MemberKey);
public interface IMaterialEffectsGrantIssuer
{
    AppUpdateReview AuthorizeEffects(AppUpdateReview fresh, MaterialEffectsGrant grant);
}
public static class MaterialEffectsPolicy
{
    public static string Digest(AppUpdateReview review) => Hash(review.MaterialEffects);
    internal static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    public static bool Required(AppUpdateReview review) => review.MaterialEffects is not null;
    public static MaterialEffectsGrant Grant(AppUpdateReview displayed, DisplayedEffectsConsent? consent, Guid confirmation, string queue)
    {
        if (!Required(displayed) || consent is null || !ReferenceEquals(consent.DisplayedReview, displayed) || consent.EffectsDigest != Digest(displayed))
            throw new InvalidOperationException("Consent to the material effects of this exact displayed review is required.");
        return new(confirmation, displayed.CanonicalFingerprint, consent.EffectsDigest, queue, InstalledInstanceKey.For(displayed.Row.Installed));
    }
    public static void RequireGrant(AppUpdateReview review)
    {
        var grant = review.MaterialConsent;
        if (!Required(review) || grant is null || grant.ConfirmationId == Guid.Empty || !FirefoxVendorPolicy.Hash256(grant.QueueFingerprint)
            || grant.ReviewFingerprint != review.CanonicalFingerprint || grant.EffectsDigest != Digest(review)
            || grant.MemberKey != InstalledInstanceKey.For(review.Row.Installed))
            throw new InvalidOperationException("Missing or changed material-effects consent.");
    }
}
