using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
namespace Upracadabra.Core.AppUpdates;

// Physical vendor evidence is additive: the native channel and registry witness remain untouched.
public sealed record FirefoxInstallationProof(string OriginalFingerprint, string Root, string DirectoryIdentity,
    string ExecutableIdentity, string ExecutableSha256, string Version, string Architecture, string Locale,
    string ChannelSha256, string MarSha256, string SettingsFingerprint, string AgentId, int RegisterDefaultAgent,
    string AgentTaskFingerprint, string CustomFilesFingerprint)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public FirefoxLauncherTelemetryProof? LauncherTelemetry { get; init; }
    public bool Binds(InstalledApp app) => IsBounded && OriginalFingerprint == UpdatePlanningRequest.Fingerprint(app with { FirefoxInstallation = null })
        && app.Scope == "machine" && app.InstalledVersion == Version && !app.ConflictingVersions && !app.IdentityEvidenceIncomplete
        && !app.HasConflictingKnownChannels && app.Channel is null or "" && (app.Architecture is null || app.Architecture == Architecture)
        && app.IdentityEvidence.Count(x => x.Kind == "registry" && x.Scope == "machine" && x.PayloadRoot?.TrimEnd('\\') == Root && x.Version == Version) == 1;
    public bool IsBounded => Architecture == "x64" && Locale == "en-US" && FirefoxVendorPolicy.ValidVersion(Version)
        && Root.Length is > 3 and <= 512 && !Root.Any(c => char.IsControl(c) || c == '"')
        && RegisterDefaultAgent is 0 or 1 && Regex.IsMatch(AgentId, "\\A[A-F0-9]{16}\\z")
        && new[] { OriginalFingerprint, ExecutableSha256, ChannelSha256, MarSha256, SettingsFingerprint, AgentTaskFingerprint, CustomFilesFingerprint }.All(FirefoxVendorPolicy.Hash256)
        && new[] { DirectoryIdentity, ExecutableIdentity }.All(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 128);
}
public sealed record FirefoxVendorTarget(string OriginalFingerprint, string ProofFingerprint, string Version, DateTimeOffset CheckedAt)
{
    public ReleaseMetadata Release => new(FirefoxVendorPolicy.Source, FirefoxVendorPolicy.Package, Version, "release", "x64", "exe", null) { Scope = "machine", IsApplicable = true };
    public bool Binds(InstalledApp app, DateTimeOffset now) => Version == FirefoxPrivacyPolicy.ReviewedVersion && app.FirefoxInstallation is { LauncherTelemetry.IsBounded: true } proof && proof.Binds(app)
        && OriginalFingerprint == UpdatePlanningRequest.Fingerprint(app) && ProofFingerprint == FirefoxVendorPolicy.Fingerprint(proof)
        && FirefoxVendorPolicy.ValidVersion(Version) && NumericReleaseVersion.Compare(Version, app.InstalledVersion, false) == VersionRelation.Greater
        && CheckedAt <= now && now - CheckedAt <= TimeSpan.FromHours(6);
}
public sealed record FirefoxVendorReceipt(FirefoxVendorTarget Target, string Url, long Size, string Sha512, DateTimeOffset CheckedAt,
    string Recipe, string Disclosure)
{
    public bool ValidHistorical(InstalledApp app, DateTimeOffset now) => Valid(app, now) || app.FirefoxInstallation is { LauncherTelemetry.IsBounded: true } current && (Disclosure == FirefoxPrivacyPolicy.Disclosure0312(current) || Disclosure == FirefoxPrivacyPolicy.Disclosure0313(current)) && (this with { Disclosure = FirefoxVendorPolicy.Disclosure(current) }).Valid(app, now) || app.FirefoxInstallation is { LauncherTelemetry: null } p && p.Binds(app)
        && Target.OriginalFingerprint == UpdatePlanningRequest.Fingerprint(app) && Target.ProofFingerprint == FirefoxVendorPolicy.Fingerprint(p)
        && FirefoxVendorPolicy.ValidVersion(Target.Version) && NumericReleaseVersion.Compare(Target.Version, app.InstalledVersion, false) == VersionRelation.Greater
        && Target.CheckedAt <= now && now - Target.CheckedAt <= TimeSpan.FromHours(6) && CheckedAt <= now && now - CheckedAt <= TimeSpan.FromMinutes(5)
        && Url == FirefoxVendorPolicy.ArtifactUrl(Target.Version) && Size is > 0 and <= FirefoxVendorPolicy.MaximumInstaller
        && Regex.IsMatch(Sha512, "\\A[0-9A-Fa-f]{128}\\z") && Recipe == FirefoxVendorPolicy.Recipe(p) && Disclosure == FirefoxVendorPolicy.LegacyDisclosure(p);
    public bool Valid(InstalledApp app, DateTimeOffset now) => app.FirefoxInstallation?.LauncherTelemetry?.IsBounded == true && Target.Binds(app, now) && CheckedAt <= now && now - CheckedAt <= TimeSpan.FromMinutes(5)
        && Url == FirefoxVendorPolicy.ArtifactUrl(Target.Version) && Size is > 0 and <= FirefoxVendorPolicy.MaximumInstaller
        && Regex.IsMatch(Sha512, "\\A[0-9A-Fa-f]{128}\\z") && Recipe == FirefoxVendorPolicy.Recipe(app.FirefoxInstallation!)
        && Disclosure == FirefoxVendorPolicy.Disclosure(app.FirefoxInstallation!);
}
public static class SelectedExecutionTarget
{
    public static ReleaseMetadata? For(AppRow row) => row.Catalog.PythonSetup is { } python
        && PythonSetupPolicy.Binds(row.Installed, row.Catalog, DateTimeOffset.UtcNow)
        ? PythonSetupPolicy.Release(python) : row.Catalog.VendorTarget?.Release ?? row.Catalog.NativeTargetProof?.SelectedTarget
        ?? (row.Catalog.Latest is {} latest && row.Catalog.InstalledCopy is {} copy
            && copy.UpdateAssessment?.CanOffer(row.Installed, copy, latest, DateTimeOffset.UtcNow) == true
            ? copy.UpdateAssessment.DefaultRelease : row.Catalog.Latest);
}
public static class FirefoxVendorPolicy
{
    public const string Adapter = "mozilla-firefox-release", Source = "archive.mozilla.org", Package = "firefox-release";
    public const long MaximumInstaller = 200_000_000;
    public static bool ValidVersion(string? value) => value is not null && Regex.IsMatch(value, @"\A[1-9][0-9]{0,3}\.[0-9]{1,3}(\.[0-9]{1,3})?\z");
    public static bool Hash256(string? value) => value is not null && Regex.IsMatch(value, @"\A[0-9A-F]{64}\z");
    public static string Fingerprint<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
    public static string ArtifactPath(string version) => ValidVersion(version) ? $"win64/en-US/Firefox Setup {version}.exe" : throw new InvalidOperationException("Invalid Mozilla version.");
    public static string ArtifactUrl(string version) => $"https://archive.mozilla.org/pub/firefox/releases/{version}/{ArtifactPath(version).Replace(" ", "%20")}";
    public static string Recipe(FirefoxInstallationProof p) => $"/InstallDirectoryPath=\"{p.Root}\" /DesktopShortcut=false /DesktopLauncher=false /StartMenuShortcut=false /TaskbarShortcut=false /PrivateBrowsingShortcut=false /MaintenanceService=false /RemoveDistributionDir=false /OptionalExtensions=false /PreventRebootRequired=true /RegisterDefaultAgent={(p.RegisterDefaultAgent == 1 ? "true" : "false")}";
    public static string Disclosure(FirefoxInstallationProof p) => FirefoxPrivacyPolicy.Disclosure(p);
    internal static string LegacyDisclosure(FirefoxInstallationProof p) => "Close Firefox first. Mozilla's full installer runs silently after Windows approval and updates the existing installation. Existing custom settings are checked after installation. No new shortcuts, launcher, bundled extensions or maintenance service are requested; an existing maintenance service remains. Normal installer registration and telemetry writes occur. "
        + (p.RegisterDefaultAgent == 1 ? "Your enabled default browser agent is preserved; its existing task is re-registered and its daily trigger time resets." : "Your default browser agent opt-out is preserved.");
    public static FirefoxVendorTarget? Select(InstalledApp app, CatalogResult native, IEnumerable<ReleaseObservation> observations, DateTimeOffset now)
    {
        if (FirefoxReleaseEvidence.HasKey(app) || app.FirefoxInstallation is not { } proof || !proof.Binds(app) || proof.LauncherTelemetry?.IsBounded != true || native.IdentityConflict) return null;
        var official = observations.Where(x => x.Binding.ProviderId == "mozilla" && x.Binding.SourceId == "product-details.mozilla.org"
            && x.Binding.PackageId == "firefox-stable" && x.Binding.ReleaseChannel == "stable" && x.Binding.Binds(app)
            && x.MetadataUri?.AbsoluteUri == FirefoxVendorMetadata.VersionsUrl && x.IsFresh(now) && ValidVersion(x.Version)).ToArray();
        if (official.Length != 1 || official[0].Version != FirefoxPrivacyPolicy.ReviewedVersion || NumericReleaseVersion.Compare(official[0].Version, app.InstalledVersion, false) != VersionRelation.Greater
            || native.Latest is { } target && NumericReleaseVersion.Compare(official[0].Version, target.Version, false) == VersionRelation.Less) return null;
        return new(UpdatePlanningRequest.Fingerprint(app), Fingerprint(proof), official[0].Version!, official[0].CheckedAt);
    }
    public static string ParseChecksum(string text, string version)
    {
        if (text.Length > 8_000_000) throw new InvalidOperationException("Checksum metadata exceeds budget.");
        var matches = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var match = Regex.Match(line.TrimEnd('\r'), @"\A([0-9a-fA-F]{128}) [ *](.+)\z");
            if (!match.Success) throw new InvalidOperationException("Malformed Mozilla checksum metadata.");
            if (match.Groups[2].Value == ArtifactPath(version)) matches.Add(match.Groups[1].Value.ToUpperInvariant());
        }
        return matches.Count == 1 ? matches[0] : throw new InvalidOperationException("Missing or duplicate exact Mozilla checksum.");
    }
}
