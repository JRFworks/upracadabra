using System.Text.Json.Serialization;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
namespace Upracadabra.Core.AppUpdates;

// Absence is an observed state. Null proof means no observation, never permission.
public enum FirefoxLauncherTelemetryState { Absent, Disabled, Enabled }
public sealed record FirefoxLauncherTelemetryProof(FirefoxLauncherTelemetryState Registry64, FirefoxLauncherTelemetryState Registry32)
{
    public bool IsBounded => Enum.IsDefined(Registry64) && Registry64 == Registry32;
}
// An explicit UI action carries the actual displayed object, not a generic Yes or legal acceptance.
public sealed record FirefoxPrivacyChoice(AppUpdateReview DisplayedReview, string EffectsDigest);
public sealed record FirefoxPrivacyGrant(Guid ConfirmationId, string ReviewFingerprint, string EffectsDigest, string QueueFingerprint, string MemberKey);
public interface IFirefoxPrivacyGrantIssuer
{
    AppUpdateReview AuthorizePrivacy(AppUpdateReview fresh, FirefoxPrivacyGrant grant);
}
public static class FirefoxPrivacyPolicy
{
    public const string ReviewedVersion = "158.0";
    public const string SourceReceiptSha256 = "A187D38BBA1DD72F5DC94F2ED2A5D5C234F9E08E5CAB8DFE44BCDE00CF68F9AF";
    public const string SemanticsProfile = "mozilla-full-installer-158.0-hg-tag-receipt-v1";
    public const string BlockedReason = "Firefox needs a supported full-installer privacy review for this installation and version. Use its official page.";
    public static bool BlocksNative(AppRow row) => BlocksNative(row.Installed, row.Catalog.Latest?.SourceId, row.Catalog.Latest?.PackageId);
    public static bool BlocksNative(InstalledApp app, string? source, string? package) => source == ManifestResolver.PublicSourceId && package == "Mozilla.Firefox"
        && (FirefoxReleaseEvidence.HasKey(app)
        || app.Scope == "machine" && app.Architecture is null or "x64" && app.Channel is null or ""
        && IndependentIdentityRules.Resolve(app).Proof?.NativePackageId == "Mozilla.Firefox"
        && app.IdentityEvidence.Any(w => w.Kind == "registry" && w.View == "64" && w.Key == $"Mozilla Firefox {app.InstalledVersion} (x64 en-US)"));
    internal static string Disclosure0312(FirefoxInstallationProof p) =>
        $"Mozilla's full installer updates {p.Root} to Firefox {ReviewedVersion} silently after Windows approval. "
        + $"The current Windows user's launcher telemetry mirror for {p.Root}\\firefox.exe is {State(p.LauncherTelemetry)}. The installer writes Enabled (1), even when it was Disabled (0) or absent, then starts an install background task using a separate temporary profile. "
        + "The installer may send Mozilla install diagnostics: version, system, installation outcome and browser-default information, independently of browsing-profile privacy choices. A launcher network send caused by this mirror is not established. "
        + (p.RegisterDefaultAgent == 1 ? "Observed default browser agent registration is 1 with an enabled owned task; the installer requests re-registration. If re-registration occurs, its daily trigger time resets. Separate agent preferences can prevent registration or telemetry; an enabled task does not prove either. This recorded state is not personal consent. " : "Observed default browser agent registration is 0 with no task. Registration stays disabled; no task is requested. This does not prevent the launcher write or install background task. ")
        + "Only the same installation, checked installation files, registration state and resulting Enabled launcher mirror are verified afterward. Browsing-profile settings are not read or verified. No new shortcuts, launcher, bundled extensions or maintenance service are requested. "
        + "This review uses saved Mozilla 158.0 tag-source evidence; exact deployed-build source identity and all network activity were not proved.";
    internal static string Disclosure0313(FirefoxInstallationProof p) =>
        $"Mozilla's full installer updates {p.Root} to Firefox {ReviewedVersion} silently after Windows approval. The launcher telemetry setting is currently {State(p.LauncherTelemetry)}; the installer sets it to On even if it was Off or absent. "
        + "A launcher transmission caused by this setting has not been established. The installation task uses a separate temporary profile and may send version, system, installation-outcome and browser-default information to Mozilla. Browser data-sharing choices do not govern these installation diagnostics. "
        + (p.RegisterDefaultAgent == 1 ? "Observed default-browser-agent registration is 1 with an enabled owned task. Re-registration may recreate that task and reset its daily run time. Separate agent preferences can prevent registration or telemetry. Observed registration is not personal consent. " : "Observed default-browser-agent registration is 0 with no task. The installer is instructed to keep registration disabled; no task is requested. This does not prevent the launcher setting change or installation task. ")
        + "Afterward, checks cover the same installation, checked installation files, recorded registration state and the launcher setting being On. For registration 0, the absent task is also checked; for registration 1, the task's daily run time may change. Browser privacy preferences are not read or verified. No new shortcuts, desktop launcher, bundled extensions or maintenance service are requested. This does not guarantee all settings or network behavior. "
        + "Official publication provenance is established for Firefox 158.0 shipped build 2: Mozilla Shipit source eb9a6e3a736802c8e080a76c44dc81f409d99d54 corresponds to GitHub 3c71aeacdb296402e41fb2084b13e797d1770642; saved and immutable installer source bytes match SHA-256 A187D38BBA1DD72F5DC94F2ED2A5D5C234F9E08E5CAB8DFE44BCDE00CF68F9AF. Independent reproducible-build verification and live privacy outcomes are not established.";
    public static MaterialEffectsDescription Effects(FirefoxInstallationProof p) => new(
        "mozilla-full-installer-158.0-shipped-build2-v3",
        p.LauncherTelemetry?.IsBounded == true && p.LauncherTelemetry.Registry64 == FirefoxLauncherTelemetryState.Enabled
            ? "Firefox's installer may send update and computer details to Mozilla, even if data sharing is off in Firefox."
                + (p.RegisterDefaultAgent == 1 ? " It may also reset Firefox's existing background-check schedule." : "")
            : p.RegisterDefaultAgent == 1
                ? "This update turns on a Firefox data-sharing setting and may reset its existing background-check schedule. The installer may also send update and computer details to Mozilla, even if data sharing is off in Firefox."
                : "This update turns on a Firefox data-sharing setting. The installer may also send update and computer details to Mozilla, even if data sharing is off in Firefox.",
        Disclosure(p), p.Root);
    public static string Disclosure(FirefoxInstallationProof p) =>
        $"Mozilla's full installer updates {p.Root} to Firefox {ReviewedVersion} silently after Windows approval. It may send installation diagnostics, including Firefox version, Windows information, installation results and default-browser information. Firefox's browser data-sharing choices do not control this installer report.\n\n"
        + (p.LauncherTelemetry?.IsBounded != true ? "The launcher telemetry state is unproved. " : p.LauncherTelemetry.Registry64 switch {
            FirefoxLauncherTelemetryState.Enabled => "The launcher telemetry setting is already On; the installer writes On again. ",
            FirefoxLauncherTelemetryState.Disabled => "The launcher telemetry setting is currently Off; the installer turns it On. ",
            _ => "There is no recorded launcher telemetry value; the installer creates it as On. " })
        + "A transmission caused by that launcher setting has not been established. The installer separately runs cleanup using a temporary Firefox profile. Browser privacy preferences are not read or verified.\n\n"
        + (p.RegisterDefaultAgent == 1 ? "The installer may recreate Firefox's existing background-check task with its standard daily schedule. Its current schedule and other task customizations may be replaced. Separate agent settings can prevent registration or telemetry. Observed registration is not personal consent. " : "Default-browser-agent registration remains disabled and no task is requested. ")
        + "Afterward, checks cover the same installation, checked installation files, recorded registration state and the launcher setting being On. For registration 0, the absent task is also checked; for registration 1, task timing and customizations are not verified as preserved. No new shortcuts, desktop launcher, bundled extensions or maintenance service are requested. These checks do not verify all settings or network behavior.\n\n"
        + "Official publication provenance is established for Firefox 158.0 shipped build 2: Mozilla Shipit source eb9a6e3a736802c8e080a76c44dc81f409d99d54 corresponds to GitHub 3c71aeacdb296402e41fb2084b13e797d1770642; saved and immutable installer source bytes match SHA-256 A187D38BBA1DD72F5DC94F2ED2A5D5C234F9E08E5CAB8DFE44BCDE00CF68F9AF. Independent reproducible-build verification and live privacy outcomes are not established.";
    private static string State(FirefoxLauncherTelemetryProof? p) => p?.IsBounded == true ? p.Registry64 switch { FirefoxLauncherTelemetryState.Absent => "absent", FirefoxLauncherTelemetryState.Disabled => "Disabled (0)", _ => "Enabled (1)" } : "unproved";
    public static string EffectsDigest(AppUpdateReview review) => FirefoxVendorPolicy.Fingerprint(new { SemanticsProfile, SourceReceiptSha256, review.VendorReceipt });
    public static bool Required(AppUpdateReview review) => review.VendorReceipt is not null || review.SelectionMode == NativeSelectionMode.FirefoxVendorReleaseV1;
    public static FirefoxPrivacyGrant Grant(AppUpdateReview displayed, FirefoxPrivacyChoice? choice, Guid confirmation, string queue)
    {
        if (choice is null || !ReferenceEquals(choice.DisplayedReview, displayed) || choice.EffectsDigest != EffectsDigest(displayed))
            throw new InvalidOperationException("Firefox privacy acknowledgement is required for this exact displayed review.");
        return new(confirmation, displayed.CanonicalFingerprint, choice.EffectsDigest, queue, InstalledInstanceKey.For(displayed.Row.Installed));
    }
    public static void RequireGrant(AppUpdateReview review)
    {
        var grant = review.FirefoxPrivacy;
        if (grant is null || grant.ConfirmationId == Guid.Empty || !FirefoxVendorPolicy.Hash256(grant.QueueFingerprint)
            || grant.ReviewFingerprint != review.CanonicalFingerprint || grant.EffectsDigest != EffectsDigest(review)
            || grant.MemberKey != InstalledInstanceKey.For(review.Row.Installed))
            throw new InvalidOperationException("Missing or changed Firefox privacy acknowledgement.");
    }
}
