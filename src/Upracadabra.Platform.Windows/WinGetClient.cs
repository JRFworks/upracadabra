using System.Collections.Concurrent;
using Microsoft.Management.Deployment;
using Windows.System;
using Upracadabra.Core.Inventory;

using Upracadabra.Core.Catalog;
namespace Upracadabra.Platform.Windows;

/// <summary>Read-only catalog boundary. No WinGet install/download/remove/repair calls.</summary>
public sealed class WinGetClient : IReadOnlyCatalog, IRuntimeDownloadSource
{
    private readonly MicrosoftRuntimeDownload runtimeDownloads = new();
    public Task<RuntimeDownload> ReadRuntimeDownloadAsync(string architecture, CancellationToken token) =>
        runtimeDownloads.ReadAsync(architecture, token);
    public Task<InstalledServicingAssessment?> AssessServicingAsync(InstalledApp app, string sourceId, string packageId, CancellationToken cancellationToken)
        => Task.Run(() => new VCRuntimeServicingReader().Read(app, sourceId, packageId, cancellationToken), cancellationToken);
    private readonly InstalledCopyTargeting installedCopyTargeting;
    public WinGetClient(IInstalledCopyCatalog? installedCatalog = null) { installedCopyTargeting = new(installedCatalog ?? new WinGetInstalledCopyCatalog()); Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.RegisterRoots(()=>{versions.Clear();catalog=null;SourceUpdatedAt=null;}); }
    public async Task<InstalledCopyAssessment?> AssessInstalledCopyAsync(InstalledApp app, string sourceId, string packageId, CancellationToken cancellationToken)
        => await installedCopyTargeting.AssessAsync(app, sourceId, packageId, cancellationToken);

    private readonly ConcurrentDictionary<(string, string, string, string), PackageVersionInfo> versions = new();
    private readonly SemaphoreSlim connectionLock = new(1, 1);
    private PackageCatalog? catalog;
    public DateTimeOffset? SourceUpdatedAt { get; private set; }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        await connectionLock.WaitAsync(cancellationToken);
        try
        {
            var reference = new PackageManager().GetPredefinedPackageCatalog(PredefinedPackageCatalog.OpenWindowsCatalog);
            if (reference.Info.Id != ManifestResolver.PublicSourceId || reference.Info.Origin != PackageCatalogOrigin.Predefined)
                throw new InvalidOperationException("The expected public WinGet source is unavailable.");
            reference.AcceptSourceAgreements = false;
            reference.PackageCatalogBackgroundUpdateInterval = TimeSpan.Zero;
            // Foreground cancellation is owned by RefreshCoordinator. Await actual
            // native completion here so a cancelled wrapper cannot free its work slot.
            var result = await reference.RefreshPackageCatalogAsync().AsTask();
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Status != RefreshPackageCatalogStatus.Ok) throw new InvalidOperationException($"Public catalog metadata refresh: {result.Status} (0x{result.ExtendedErrorCode?.HResult:X8}).");
            catalog = null; versions.Clear(); runtimeDownloads.Reset(); SourceUpdatedAt = reference.Info.LastUpdateTime;
        }
        finally { connectionLock.Release(); }
    }

    public async Task<IReadOnlyList<string>> FindIdentityAsync(string? productCode, string? packageFamilyName, CancellationToken cancellationToken)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        if (string.IsNullOrWhiteSpace(productCode) && string.IsNullOrWhiteSpace(packageFamilyName)) return [];
        var source = await GetCatalogAsync(cancellationToken);
        var options = new FindPackagesOptions { ResultLimit = 10 };
        if (!string.IsNullOrWhiteSpace(productCode)) options.Filters.Add(new PackageMatchFilter { Field = PackageMatchField.ProductCode, Option = PackageFieldMatchOption.EqualsCaseInsensitive, Value = productCode });
        if (!string.IsNullOrWhiteSpace(packageFamilyName)) options.Filters.Add(new PackageMatchFilter { Field = PackageMatchField.PackageFamilyName, Option = PackageFieldMatchOption.EqualsCaseInsensitive, Value = packageFamilyName });
        var found = await source.FindPackagesAsync(options).AsTask(); cancellationToken.ThrowIfCancellationRequested();
        if (found.Status != FindPackagesResultStatus.Ok) throw new InvalidOperationException($"Exact installation-identifier lookup: {found.Status}.");
        if (found.WasLimitExceeded) throw new InvalidOperationException("Exact installation-identifier results were truncated; unique identity cannot be established.");
        var ids = new List<string>();
        for (var i = 0; i < found.Matches.Count; i++) ids.Add(found.Matches[i].CatalogPackage.Id);
        return ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<PackageCatalog> GetCatalogAsync(CancellationToken cancellationToken)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        await connectionLock.WaitAsync(cancellationToken);
        try
        {
            if (catalog is not null) return catalog;
            var reference = new PackageManager().GetPredefinedPackageCatalog(PredefinedPackageCatalog.OpenWindowsCatalog);
            if (reference.Info.Id != ManifestResolver.PublicSourceId || reference.Info.Origin != PackageCatalogOrigin.Predefined)
                throw new InvalidOperationException("The expected public WinGet source is unavailable.");
            reference.AcceptSourceAgreements = false;
            reference.PackageCatalogBackgroundUpdateInterval = TimeSpan.Zero;
            var result = await reference.ConnectAsync().AsTask(); cancellationToken.ThrowIfCancellationRequested();
            if (result.Status != ConnectResultStatus.Ok) throw new InvalidOperationException($"WinGet source connection: {result.Status}; HRESULT 0x{result.ExtendedErrorCode?.HResult:X8}");
            SourceUpdatedAt = reference.Info.LastUpdateTime;
            return catalog = result.PackageCatalog;
        }
        finally { connectionLock.Release(); }
    }

    public async Task<IReadOnlyList<ReleaseMetadata>> GetVersionCandidatesAsync(string sourceId, string packageId, string architecture, CancellationToken cancellationToken)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        if (sourceId != ManifestResolver.PublicSourceId) throw new InvalidOperationException("Only the predefined public WinGet catalog is supported.");
        var source = await GetCatalogAsync(cancellationToken);
        var options = new FindPackagesOptions { ResultLimit = 2 };
        options.Filters.Add(new PackageMatchFilter { Field = PackageMatchField.Id, Option = PackageFieldMatchOption.Equals, Value = packageId });
        var found = await source.FindPackagesAsync(options).AsTask(); cancellationToken.ThrowIfCancellationRequested();
        if (found.Status != FindPackagesResultStatus.Ok) throw new InvalidOperationException($"WinGet lookup: {found.Status}");
        if (found.Matches.Count != 1 || found.WasLimitExceeded) return [];
        var package = found.Matches[0].CatalogPackage;
        var result = new List<ReleaseMetadata>();
        var available = package.AvailableVersions;
        for (var index = 0; index < available.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = available[index];
            var info = package.GetPackageVersionInfo(key);
            if (info is null) continue;
            var release = new ReleaseMetadata(sourceId, package.Id, key.Version, key.Channel, architecture, "unknown", null) { SourceUpdatedAt = SourceUpdatedAt };
            versions[Key(release)] = info;
            result.Add(release);
        }
        return result;
    }

    public VersionRelation CompareVersions(ReleaseMetadata candidate, string installedVersion)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        if (string.IsNullOrWhiteSpace(installedVersion) || installedVersion.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(candidate.Version) || candidate.Version.Equals("unknown", StringComparison.OrdinalIgnoreCase)) return VersionRelation.Unknown;
        if (!versions.TryGetValue(Key(candidate), out var info)) return VersionRelation.Unknown;
        return info.CompareToVersion(installedVersion) switch { CompareResult.Lesser => VersionRelation.Less, CompareResult.Equal => VersionRelation.Equal,
            CompareResult.Greater => VersionRelation.Greater, _ => VersionRelation.Unknown };
    }

    public async Task<ReleaseMetadata> EnrichAsync(ReleaseMetadata candidate, string scope, string installerType, CancellationToken cancellationToken)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        cancellationToken.ThrowIfCancellationRequested();
        if (!versions.TryGetValue(Key(candidate), out var info)) throw new InvalidOperationException("Version metadata was not acquired from this catalog.");
        var options = new InstallOptions();
        options.AllowedArchitectures.Clear();
        if (!Enum.TryParse<ProcessorArchitecture>(candidate.Architecture, true, out var architecture)) return candidate with { IsApplicable = null };
        options.AllowedArchitectures.Add(architecture);
        options.PackageInstallScope = scope switch { "user" => PackageInstallScope.UserOrUnknown, "machine" => PackageInstallScope.SystemOrUnknown, _ => PackageInstallScope.Any };
        if (Enum.TryParse<PackageInstallerType>(installerType, true, out var type)) options.InstallerType = type;
        var applicable = info.HasApplicableInstaller(options);
        var metadata = info.GetCatalogPackageMetadata();
        Uri.TryCreate(metadata.PackageUrl, UriKind.Absolute, out var page);
        if (!InstallerLinkPolicy.IsSafeHttps(page)) page = null;
        var result = candidate with { IsApplicable = applicable, OfficialPage = page };
        if (!applicable) return result;
        var installer = info.GetApplicableInstaller(options);
        result = result with { Architecture = installer.Architecture.ToString().ToLowerInvariant(), InstallerType = installer.InstallerType.ToString().ToLowerInvariant(),
            Scope = installer.Scope switch { PackageInstallerScope.User => "user", PackageInstallerScope.System => "machine", _ => "unknown" } };
        return result with { InstallerUri = null };
    }

    public Task<Uri?> GetOfficialPageAsync(ReleaseMetadata release, CancellationToken cancellationToken)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        cancellationToken.ThrowIfCancellationRequested();
        if (OfficialDownloadPages.Find(release.SourceId,release.PackageId) is { } known) return Task.FromResult<Uri?>(known);
        if (!versions.TryGetValue(Key(release), out var info)) return Task.FromResult<Uri?>(null);
        Uri.TryCreate(info.GetCatalogPackageMetadata().PackageUrl, UriKind.Absolute, out var page);
        return Task.FromResult(OfficialPagePolicy.IsPageUri(page) ? page : null);
    }

    public async Task<InstallationFacts?> ResolveInstallationFactsAsync(InstalledApp app, IReadOnlyList<ReleaseMetadata> releases, CancellationToken cancellationToken)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        if (string.IsNullOrWhiteSpace(app.InstalledVersion) || app.ConflictingVersions || app.Channel is null) return null;
        var installed = releases.Where(x => x.Channel == app.Channel && CompareVersions(x, app.InstalledVersion) == VersionRelation.Equal).ToList();
        if (installed.Count != 1) return null;
        var yaml = await PublicManifestClient.TryReadAsync(installed[0], cancellationToken);
        return yaml is null ? null : ManifestResolver.FindInstallationFacts(installed[0], app, yaml);
    }
    public Task<Uri?> GetProductPageAsync(ReleaseMetadata release,CancellationToken cancellationToken)
    {
        using var nativeRead = Upracadabra.Core.AppUpdates.NativeReadLifetime.Shared.Enter();
        cancellationToken.ThrowIfCancellationRequested();
        if(release.SourceId!=ManifestResolver.PublicSourceId || !versions.TryGetValue(Key(release),out var info))return Task.FromResult<Uri?>(null);
        Uri.TryCreate(info.GetCatalogPackageMetadata().PackageUrl,UriKind.Absolute,out var uri);
        return Task.FromResult(OfficialPagePolicy.IsPageUri(uri)?uri:null);
    }

    private static (string, string, string, string) Key(ReleaseMetadata release) => (release.SourceId, release.PackageId, release.Version, release.Channel);
}

public static class PublicManifestClient
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };

    public static async Task<string?> TryReadAsync(ReleaseMetadata selected, CancellationToken cancellationToken)
    {
        if (selected.SourceId != ManifestResolver.PublicSourceId) return null;
        if (!System.Text.RegularExpressions.Regex.IsMatch(selected.PackageId, @"^[A-Za-z0-9][A-Za-z0-9.+-]{0,199}$") ||
            selected.Version.Length > 100 || selected.Version.Any(char.IsControl)) return null;
        var id = selected.PackageId;
        var path = $"manifests/{char.ToLowerInvariant(id[0])}/{string.Join('/', id.Split('.').Select(Uri.EscapeDataString))}/{Uri.EscapeDataString(selected.Version)}";
        foreach (var file in new[] { $"{id}.installer.yaml", $"{id}.yaml" })
        {
            using var response = await Client.GetAsync($"https://raw.githubusercontent.com/microsoft/winget-pkgs/master/{path}/{file}", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) continue;
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > 2_000_000) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();
            var bytes = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(bytes, cancellationToken)) > 0)
            {
                if (buffer.Length + count > 2_000_000) return null;
                await buffer.WriteAsync(bytes.AsMemory(0, count), cancellationToken);
            }
            return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
        }
        return null;
    }
}
