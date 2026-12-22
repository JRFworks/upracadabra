using Upracadabra.Core.Refresh;

namespace Upracadabra.Core.Inventory;

public sealed class InventoryReader(IEnumerable<IInventorySource> sources, TimeProvider? timeProvider = null,
    TimeSpan? sourceBudget = null, ProviderWorkLimiter? workLimiter = null) : IInventoryReader
{
    private readonly IInventorySource[] sources = sources.ToArray();
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    public ProviderWorkLimiter WorkLimiter { get; } = workLimiter ?? new();
    public async Task<InventorySnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        // Start independent views together so a stalled WinGet view cannot suppress local fallbacks.
        var results = await Task.WhenAll(sources.Select(ReadSourceAsync));
        cancellationToken.ThrowIfCancellationRequested();
        return new(Merge(results.SelectMany(result => result.Apps)), results.SelectMany(result => result.CoverageWarnings).ToList(), clock.GetUtcNow())
            { SourceRecordCount = results.Sum(result => result.Apps.Count) };

        async Task<InventorySnapshot> ReadSourceAsync(IInventorySource source)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return await WorkLimiter.InvokeAsync(source.ReadAsync, cancellationToken, sourceBudget ?? TimeSpan.FromSeconds(30), clock); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { return new([], [$"{source.GetType().Name}: inventory source budget exceeded; other views retained."], clock.GetUtcNow()); }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            { return new([], [$"{source.GetType().Name}: unavailable (0x{error.HResult:X8}); other views retained."], clock.GetUtcNow()); }
        }
    }

    public static IReadOnlyList<InstalledApp> Merge(IEnumerable<InstalledApp> apps)
    {
        var rows = apps.Select((app, index) => (app, index))
        .GroupBy(item => (item.app.Identity, item.app.Scope, RegistrationPartition(item.app, item.index)))
        .SelectMany(group => group.Select(x => x.app.Architecture).Where(x => x is not null).Distinct().Count() <= 1
            ? new[] { MergeGroup(group.Select(x => x.app)) }
            : group.GroupBy(x => x.app.Architecture).Select(architecture => MergeGroup(architecture.Select(x => x.app)))).ToList();
        // Only a unique, exact collector-owned registration may bridge differing identities.
        // Keep the WinGet identity as the action target and the other aliases as witnesses.
        var consumed = new HashSet<int>();
        var result = new List<InstalledApp>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (consumed.Contains(i)) continue;
            var source = rows[i];
            if (!source.IdentityEvidence.Any(w => w.Kind is "winget-arp" or "winget-msix")) continue;
            var candidates = Enumerable.Range(0, rows.Count).Where(j => j != i && !consumed.Contains(j)
                && Corroborates(source, rows[j])).ToArray();
            if (candidates.Length == 1)
            {
                var target = candidates[0];
                // A previously visited competitor still makes the association ambiguous.
                var reverse = Enumerable.Range(0, rows.Count).Count(j => j != target
                    && Corroborates(rows[j], rows[target]));
                if (reverse == 1)
                {
                    result.Add(MergeGroup([source, rows[target]]));
                    consumed.Add(i); consumed.Add(target); continue;
                }
            }
            result.Add(source); consumed.Add(i);
        }
        result.AddRange(rows.Where((_, index) => !consumed.Contains(index)));
        return MergeCopilotAliases(MergeUniqueMsiRegistrations(MergeSharedUserViews(result)));
    }

    // Collectors can return already joined records. Collapse repeat observations
    // of the same registration before starting work, never by overwriting an offer.
    internal static IReadOnlyDictionary<string, InstalledApp> ForComparison(IEnumerable<InstalledApp> apps) =>
        Merge(apps).GroupBy(InstalledInstanceKey.For, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group =>
            {
                if (group.Count() == 1) return group.First();
                var merged = MergeGroup(group);
                // Ambiguous evidence cannot grant authority to an installer.
                if (merged.IdentityEvidence.Count == 0 || group.Any(item =>
                    item.Name != merged.Name || item.Publisher != merged.Publisher ||
                    item.CatalogPackageId != merged.CatalogPackageId || item.ProductCode != merged.ProductCode ||
                    item.PackageFamilyName != merged.PackageFamilyName || item.InstallerType != merged.InstallerType ||
                    !item.IdentityEvidence.ToHashSet().SetEquals(merged.IdentityEvidence)))
                    merged = merged with { IdentityEvidenceIncomplete = true };
                return merged;
            }, StringComparer.Ordinal);

    // HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall is shared by WOW64.
    // Keep both readings for revalidation. Never apply this to machine registrations.
    private static List<InstalledApp> MergeSharedUserViews(List<InstalledApp> rows)
    {
        var localKeys = rows.SelectMany(x => x.IdentityEvidence)
            .Where(w => w.Kind == "winget-arp" && w.Scope == "user")
            .ToLookup(w => w.Key.Split('\\').Last(), StringComparer.OrdinalIgnoreCase);
        var groups = rows.SelectMany((app, index) => app.IdentityEvidence
            .Where(w => w.Kind == "registry" && w.Scope == "user")
            .Select(w => (app, index, w))).GroupBy(x => x.w.Key, StringComparer.OrdinalIgnoreCase);
        var remove = new HashSet<int>();
        foreach (var group in groups)
        {
            var pair = group.OrderByDescending(x => x.app.IdentityEvidence.Count)
                .ThenByDescending(x => x.w.View, StringComparer.Ordinal).ToArray();
            if (pair.Length != 2) continue;
            var (owner, i, key) = pair[0];
            var (mirror, j, other) = pair[1];
            if (i == j || mirror.IdentityEvidence.Count != 1
                || !InstalledApp.AreUserMirrors(key, other) || !key.IsBounded
                || owner.IdentityEvidenceIncomplete || mirror.IdentityEvidenceIncomplete
                || owner.ConflictingVersions || mirror.ConflictingVersions || owner.HasConflictingKnownChannels
                || string.IsNullOrWhiteSpace(key.Publisher) || string.IsNullOrWhiteSpace(key.Version)
                || key.Version.Equals("unknown", StringComparison.OrdinalIgnoreCase)
                || owner.Scope != "user" || mirror.Scope != "user" || owner.InstanceCorrelation is not null
                || mirror.InstanceCorrelation is not null || mirror.CatalogPackageId is not null
                || mirror.Channel is not null || mirror.InstallerType is not null || mirror.Architecture is not null
                || mirror.PackageFamilyName is not null || owner.PackageFamilyName is not null
                || owner.Name != key.Name || mirror.Name != key.Name || mirror.Publisher != key.Publisher
                || owner.Publisher != key.Publisher || owner.InstalledVersion != key.Version
                || mirror.InstalledVersion != key.Version || owner.ObservedVersions.Any(v => v != key.Version)
                || mirror.ObservedVersions.Any(v => v != key.Version) || mirror.ObservedChannels.Count != 0) continue;

            // A GUID product can have no WinGet record. Require the canonical
            // product identity on both views as well as identical raw metadata.
            var guidPair = Guid.TryParse(key.Key, out var id) && id != Guid.Empty
                && owner.ProductCode == id.ToString("B").ToUpperInvariant() && mirror.ProductCode == owner.ProductCode
                && owner.Identity == $"product:{owner.ProductCode}:user" && mirror.Identity == owner.Identity;
            if (owner.IdentityEvidence.Count == 1)
            {
                if (!guidPair || localKeys[key.Key].Any() || owner.CatalogPackageId is not null ||
                    owner.Channel is not null || owner.ObservedChannels.Count != 0 ||
                    owner.InstallerType is not null || owner.Architecture is not null) continue;
            }
            else if (owner.IdentityEvidence.Count != 2 || localKeys[key.Key].Count() != 1
                || !guidPair && (mirror.Identity != $"registry:user:{other.View}:{other.Key}" || mirror.ProductCode is not null)
                || !owner.IdentityEvidence.Any(w => w.Kind == "winget-arp" && w.Key == owner.CatalogPackageId
                    && w.Name == key.Name && ArpMatches(w, owner, key))) continue;
            rows[i] = MergeGroup([owner, mirror]);
            remove.Add(j);
        }
        return rows.Where((_, index) => !remove.Contains(index)).ToList();
    }

    private static string RegistrationPartition(InstalledApp app, int index)
    {
        var local = app.IdentityEvidence.Where(x => x.Kind is "winget-arp" or "winget-msix" or "msix" or "registry").ToArray();
        if (local.Length == 1)
        {
            var key = local[0].Kind == "msix" ? local[0].FullName : local[0].Key;
            if (!string.IsNullOrWhiteSpace(key)) return local[0].Kind + ":"
                + (local[0].Kind == "registry" ? $"{local[0].Scope}:{local[0].View}:" : "") + key.ToUpperInvariant();
        }
        // A pre-merged ambiguous record, or a collector row without its exact
        // instance key, may not absorb a different local registration.
        if (local.Length > 1 || app.Origins.Any(x => x is "WinGet installed catalog" or "Current-user packages"))
            return "unproven:" + index;
        return "";
    }

    private static List<InstalledApp> MergeUniqueMsiRegistrations(List<InstalledApp> rows)
    {
        // MSI knows the product code but not the uninstall registry view. Its
        // registration can corroborate only one exact product/scope candidate.
        var consumed = new HashSet<int>();
        var result = new List<InstalledApp>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (consumed.Contains(i)) continue;
            var source = rows[i];
            if (source.IdentityEvidence.Count != 1 || source.IdentityEvidence[0].Kind != "msi") continue;
            var candidates = Enumerable.Range(0, rows.Count).Where(j => j != i && !consumed.Contains(j)
                && MsiMatchesRegistry(source, rows[j])).ToArray();
            if (candidates.Length != 1 || Enumerable.Range(0, rows.Count).Count(j => j != candidates[0]
                && MsiMatchesRegistry(rows[j], rows[candidates[0]])) != 1) continue;
            result.Add(MergeGroup([rows[candidates[0]], source]));
            consumed.Add(i); consumed.Add(candidates[0]);
        }
        result.AddRange(rows.Where((_, index) => !consumed.Contains(index)));
        return result;
    }

    private static bool MsiMatchesRegistry(InstalledApp msi, InstalledApp registry) =>
        msi.IdentityEvidence.Count == 1 && msi.IdentityEvidence[0] is { Kind: "msi" } msiWitness
        && !msi.IdentityEvidenceIncomplete && !registry.IdentityEvidenceIncomplete
        && registry.IdentityEvidence.Count(w => w.Kind == "registry") == 1
        && registry.IdentityEvidence.All(w => w.Kind is "registry" or "winget-arp")
        && msi.Scope == registry.Scope && msi.Identity == registry.Identity
        && msi.ProductCode?.Equals(registry.ProductCode, StringComparison.OrdinalIgnoreCase) == true
        && msiWitness.Key.Equals(registry.IdentityEvidence.Single(w => w.Kind == "registry").Key, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<InstalledApp> MergeCopilotAliases(List<InstalledApp> rows)
    {
        const string microsoftPublisher = "CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US";
        var owners = rows.Where(x => x.Scope == "machine" && x.InstalledVersion is not null
            && !x.IdentityEvidenceIncomplete && x.IdentityEvidence.Count(w => w.Kind == "registry") == 1
            && x.IdentityEvidence.Count(w => w.Kind == "winget-arp") == 1
            && x.ProductCode?.Equals("Microsoft Copilot", StringComparison.OrdinalIgnoreCase) == true
            && x.IdentityEvidence.Any(w => w.Kind == "winget-arp" && w.Key.Equals("ARP\\Machine\\X86\\Microsoft Copilot", StringComparison.OrdinalIgnoreCase))
            && x.IdentityEvidence.Any(w => w is { Kind: "registry", Key: "Microsoft Copilot", Scope: "machine", View: "32",
                Publisher: "Microsoft Corporation" } && w.Version == x.InstalledVersion && w.PayloadRoot is not null)).ToArray();
        var offices = rows.Where(x => x.InstanceCorrelation is { IsBounded: true } proof
            && !x.IdentityEvidenceIncomplete && x.IdentityEvidence.Count(w => w.Kind == "msix") == 1
            && x.Scope == "user" && x.PackageFamilyName?.Equals("Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase) == true
            && x.InstalledVersion == proof.Version && x.IdentityEvidence.Any(w => w.Kind == "msix" && w.FullName == proof.OfficeHubFullName
                && w.Name == "Microsoft.MicrosoftOfficeHub" && w.Architecture == "neutral" && w.PublisherIdentity == microsoftPublisher
                && w.EntryPointOwner == "Microsoft.MicrosoftOfficeHub_8wekyb3d8bbwe!Microsoft.MicrosoftOfficeHub"
                && w.EntryPoint == Path.Combine(proof.OwnerRoot, "copilotapp_proxy.exe")
                && w.PayloadRoot is not null && w.PayloadRoot.Equals(proof.OwnerRoot, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (owners.Length != 1 || offices.Length != 1) return rows;
        var owner = owners[0]; var office = offices[0]; var correlation = office.InstanceCorrelation!;
        var visibleLegacy = rows.Where(x => x.PackageFamilyName?.Equals("Microsoft.Copilot_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase) == true
            || x.Identity.StartsWith("family:Microsoft.Copilot_8wekyb3d8bbwe:", StringComparison.OrdinalIgnoreCase)
            || x.IdentityEvidence.Any(w => w.Kind == "msix" && w.Key.Equals("Microsoft.Copilot_8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase))).ToArray();
        if (visibleLegacy.Length > 1 || visibleLegacy.Length == 1 && !(visibleLegacy[0].Scope == "user"
            && visibleLegacy[0].InstalledVersion == correlation.Version
            && !visibleLegacy[0].IdentityEvidenceIncomplete && visibleLegacy[0].IdentityEvidence.Count(w => w.Kind == "msix") == 1
            && visibleLegacy[0].IdentityEvidence.Any(w => w.Kind == "msix" && w.FullName == correlation.LegacyFullName
                && w.Name == "Microsoft.Copilot" && w.Architecture == "neutral" && w.PublisherIdentity == microsoftPublisher
                && w.PayloadRoot is not null && w.PayloadRoot.Equals(correlation.OwnerRoot, StringComparison.OrdinalIgnoreCase)))) return rows;
        var aliases = visibleLegacy.Length == 1 ? new[] { owner, office, visibleLegacy[0] } : [owner, office];
        if (owner.InstalledVersion != correlation.Version
            || aliases.Any(x => x.HasConflictingKnownChannels)
            || aliases.SelectMany(KnownChannels).Distinct(StringComparer.Ordinal).Take(2).Count() > 1
            || !owner.IdentityEvidence.Any(w => w.Kind == "registry" && w.PayloadRoot is not null
                && w.PayloadRoot.Equals(correlation.OwnerRoot, StringComparison.OrdinalIgnoreCase))
            || rows.Count(x => x.InstanceCorrelation is not null) != 1) return rows;
        var joined = MergeGroup(aliases) with {
            InstanceCorrelation = correlation,
            // ARP owns the physical payload. Package aliases remain in witnesses,
            // never as a replacement WinGet native action identifier.
            PackageFamilyName = null,
            Architecture = owner.Architecture,
            InstallerType = owner.InstallerType,
            Channel = owner.Channel,
            CatalogPackageId = owner.CatalogPackageId
        };
        return rows.Where(x => !aliases.Any(alias => ReferenceEquals(x, alias)))
            .Append(joined).ToArray();
    }

    private static bool Corroborates(InstalledApp source, InstalledApp registration)
    {
        var local = source.IdentityEvidence.Where(x => x.Kind is "winget-arp" or "winget-msix").ToArray();
        if (source.IdentityEvidenceIncomplete || registration.IdentityEvidenceIncomplete
            || local.Length != 1 || source.HasConflictingKnownChannels || registration.HasConflictingKnownChannels
            || KnownChannels(source).Concat(KnownChannels(registration)).Distinct(StringComparer.Ordinal).Take(2).Count() > 1
            || source.ConflictingVersions || registration.ConflictingVersions
            || source.InstalledVersion is null
            || source.Scope is not null && source.Scope != registration.Scope
            || source.Architecture is not null && registration.Architecture is not null && source.Architecture != registration.Architecture)
            return false;
        return local.Any(w => w.Kind switch
        {
            "winget-arp" => ArpMatches(w, source, registration),
            "winget-msix" => source.InstalledVersion == registration.InstalledVersion && MsixMatches(w, source, registration),
            _ => false
        });
    }

    private static IEnumerable<string> KnownChannels(InstalledApp app) => app.ObservedChannels.Concat(app.Channel is null ? [] : [app.Channel]);

    private static bool ArpMatches(InstalledIdentityEvidence source, InstalledApp app, InstalledApp registration)
    {
        if (registration.Scope != app.Scope || registration.IdentityEvidence is not [{ Kind: "registry" } witness]
            || registration.InstalledVersion != witness.Version || source.Version != app.InstalledVersion) return false;
        if (source.Version != witness.Version || IsBareGuid(source, app))
        {
            if (app.IdentityEvidence.Count != 1 || app.CatalogPackageId != source.Key
                || app.Channel is not (null or "") || app.ObservedChannels.Any(c => c != "")
                || registration.ObservedChannels.Count > 0 || registration.InstallerType is not null
                || app.InstallerType is not ("exe" or "nullsoft") || string.IsNullOrWhiteSpace(app.Name)
                || app.PackageFamilyName is not null || registration.PackageFamilyName is not null
                || registration.CatalogPackageId is not null || registration.Channel is not null
                || app.InstanceCorrelation is not null || registration.InstanceCorrelation is not null
                || app.Name != witness.Name || registration.Name != witness.Name || registration.Publisher != witness.Publisher
                || app.Publisher != witness.Publisher || source.Name != witness.Name
                || app.ObservedVersions.Any(v => v != source.Version) || registration.ObservedVersions.Any(v => v != witness.Version))
                return false;
            if (source.Version != witness.Version)
            {
                // WinGet's literal Unknown and an absent DisplayVersion give us no
                // version authority. MergeGroup preserves both observations and
                // marks the version unresolved, even on subsequent merges.
                if (source.Version != "Unknown" || witness.Version != "" || app.Scope != "machine"
                    || app.InstallerType != "exe" || registration.ProductCode is not null
                    || registration.Identity != $"registry:machine:{witness.View}:{witness.Key}") return false;
            }
            else if (registration.ProductCode != app.ProductCode || registration.Identity != app.Identity) return false;
        }
        return ArpMatches(source, app, witness);
    }

    private static bool IsBareGuid(InstalledIdentityEvidence source, InstalledApp app) =>
        Guid.TryParseExact(source.Key.Split('\\').Last(), "D", out var raw) && raw != Guid.Empty
        && app.ProductCode == raw.ToString("B").ToUpperInvariant()
        && app.Identity == $"product:{app.ProductCode}:{app.Scope}";

    // The attempt journal must be able to re-establish the same shared-key
    // relationship from the saved witnesses, without dropping either view.
    internal static bool HasExactSharedUserRegistration(InstalledApp app)
    {
        if (app.Scope != "user" || app.PackageFamilyName is not null || app.InstanceCorrelation is not null
            || app.IdentityEvidence.Count != 3 || app.IdentityEvidence.Any(w => !w.IsBounded)
            || app.IdentityEvidence.Where(w => w.Kind == "winget-arp").ToArray() is not [var native]
            || app.IdentityEvidence.Where(w => w.Kind == "registry").ToArray() is not [var first, var second]
            || !InstalledApp.AreUserMirrors(first, second)
            || native.Key != app.CatalogPackageId || native.Name != first.Name || app.Name != first.Name
            || app.Publisher != first.Publisher || app.InstalledVersion != first.Version
            || app.ObservedVersions.Any(v => v != first.Version)
            || app.Identity != $"product:{app.ProductCode}:user") return false;
        return ArpMatches(native, app, first) || ArpMatches(native, app, second);
    }

    private static bool ArpMatches(InstalledIdentityEvidence source, InstalledApp app, InstalledIdentityEvidence witness)
    {
        if (app.Scope is not ("user" or "machine") || source.Scope != app.Scope) return false;
        var parts = source.Key.Split('\\');
        if (parts.Length != 4 || !parts[0].Equals("ARP", StringComparison.OrdinalIgnoreCase)
            || !parts[1].Equals(app.Scope == "machine" ? "Machine" : "User", StringComparison.OrdinalIgnoreCase)
            || !(parts[2].Equals("X86", StringComparison.OrdinalIgnoreCase) || parts[2].Equals("X64", StringComparison.OrdinalIgnoreCase))
            || string.IsNullOrEmpty(parts[3])
            || parts[3].IndexOfAny(['/', '\\']) >= 0) return false;
        var view = parts[2].Equals("X86", StringComparison.OrdinalIgnoreCase) ? "32" : "64";
        return witness.Scope == app.Scope && witness.View == view
            && witness.Key.Equals(parts[3], StringComparison.OrdinalIgnoreCase)
            && (source.Version == witness.Version || source.Version == "Unknown" && witness.Version == "" && app.Scope == "machine")
            && source.Publisher == witness.Publisher
            && (app.ProductCode?.Equals(parts[3], StringComparison.OrdinalIgnoreCase) == true
                || IsBareGuid(source, app) && parts[3].Length == 36
                && app.Name == witness.Name && source.Name == witness.Name && app.Publisher == witness.Publisher
                && !string.IsNullOrWhiteSpace(app.Publisher) && !string.IsNullOrWhiteSpace(source.Version)
                && !source.Version.Equals("Unknown", StringComparison.OrdinalIgnoreCase));
    }

    private static bool MsixMatches(InstalledIdentityEvidence source, InstalledApp app, InstalledApp registration)
    {
        if (source.Scope is not ("unknown" or "user") || registration.Scope != "user"
            || source.FullName is null || !source.Key.Equals("MSIX\\" + source.FullName, StringComparison.OrdinalIgnoreCase)
            || source.FullName.Length > 512 || app.PackageFamilyName is null) return false;
        return registration.IdentityEvidence.Count == 1 && registration.IdentityEvidence[0] is { Kind: "msix" } witness
            && witness.FullName?.Equals(source.FullName, StringComparison.OrdinalIgnoreCase) == true
            && witness.Key.Equals(app.PackageFamilyName, StringComparison.OrdinalIgnoreCase)
            && witness.Version == source.Version && witness.Architecture == registration.Architecture
            && witness.Scope == "user" && FullNameDescribes(witness);
    }

    private static bool FullNameDescribes(InstalledIdentityEvidence witness)
    {
        var suffix = witness.Key.LastIndexOf('_');
        return suffix > 0 && witness.Name == witness.Key[..suffix]
            && witness.FullName?.StartsWith($"{witness.Name}_{witness.Version}_{witness.Architecture}_", StringComparison.OrdinalIgnoreCase) == true
            && witness.FullName.EndsWith(witness.Key[suffix..], StringComparison.OrdinalIgnoreCase);
    }

    private static InstalledApp MergeGroup(IEnumerable<InstalledApp> group)
    {
            var first = group.First();
            // Null, empty and whitespace are distinct raw observations. A conflict's
            // null InstalledVersion is only a summary, not an additional observation.
            var versions = group.SelectMany(x => x.ConflictingVersions && x.ObservedVersions.Count > 0
                ? x.ObservedVersions : x.ObservedVersions.Append(x.InstalledVersion)).Distinct(StringComparer.Ordinal).ToList();
            var channels = group.SelectMany(x => x.ObservedChannels).Concat(group.Select(x => x.Channel).OfType<string>()).Distinct(StringComparer.Ordinal).Take(33).ToList();
            var witnesses = group.SelectMany(x => x.IdentityEvidence).Distinct().Take(33).ToArray();
            var correlations = group.Select(x => x.InstanceCorrelation).OfType<InstalledInstanceCorrelation>().Distinct().Take(2).ToArray();
            return first with { InstalledVersion = versions.Count == 1 ? versions[0] : null,
                IdentityEvidence = witnesses.Take(32).ToArray(),
                IdentityEvidenceIncomplete = witnesses.Length > 32 || channels.Count > 32 || channels.Any(x => x.Length > 512)
                    || correlations.Length > 1 || correlations.Any(x => !x.IsBounded) || group.Any(x => x.IdentityEvidenceIncomplete),
                InstanceCorrelation = correlations.Length == 1 ? correlations[0] : null,
                ObservedChannels = channels.Where(x => x.Length <= 512).Take(32).ToArray(),
                Architecture = group.Select(x => x.Architecture).FirstOrDefault(x => x is not null),
                Scope = group.Select(x => x.Scope).FirstOrDefault(x => x is not null),
                ConflictingVersions = versions.Count > 1 || group.Any(x => x.ConflictingVersions),
                ObservedVersions = versions,
                Channel = channels.Count == 1 ? channels[0] : null,
                Origins = group.SelectMany(x => x.Origins).Distinct().ToList(),
                ProductCode = group.Select(x => x.ProductCode).FirstOrDefault(x => x is not null),
                PackageFamilyName = group.Select(x => x.PackageFamilyName).FirstOrDefault(x => x is not null),
                CatalogPackageId = group.Select(x => x.CatalogPackageId).FirstOrDefault(x => x is not null),
                InstallerType = group.Select(x => x.InstallerType).FirstOrDefault(x => !string.IsNullOrEmpty(x)) };
    }
}
