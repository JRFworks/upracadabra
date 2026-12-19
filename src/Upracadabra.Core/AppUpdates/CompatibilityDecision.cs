using Upracadabra.Core.Catalog;
using Upracadabra.Core.Providers;

namespace Upracadabra.Core.AppUpdates;

public enum CompatibilityIssueKind { InstallerTechnology, Architecture, Scope, Channel, NativeApplicability }
public enum CompatibilityImpactKind { ProjectFormat, FeatureAvailability, SystemRequirement, Other }
public enum CompatibilityImpactCoverage { Unknown, Available }
public sealed record CompatibilityTechnicalIssue(CompatibilityIssueKind Kind,string InstalledValue,string AvailableValue,string Summary,string Evidence);
// Produced only by a supported structured vendor-metadata adapter. Free-form catalog
// release notes or generated prose are not a notice source.
public sealed record CompatibilityNotice(ProviderBinding Binding,string TargetVersion,string TargetChannel,
    CompatibilityImpactKind Kind,string Summary,Uri SourceUri,Uri OfficialPage,DateTimeOffset CheckedAt);

// Immutable, informational decision. It is not an update receipt or a migration recipe.
public sealed class CompatibilityDecision
{
    internal CompatibilityDecision(AppRow row,UpdateProductGoal goal,IEnumerable<CompatibilityTechnicalIssue> technical,
        IEnumerable<CompatibilityNotice> impacts,Uri? officialPage,DateTimeOffset checkedAt)
    {
        InstanceKey=Upracadabra.Core.Inventory.InstalledInstanceKey.For(row.Installed);SnapshotFingerprint=UpdatePlanningRequest.Fingerprint(row.Installed);Goal=goal;AppName=row.Installed.Name;
        InstalledVersion=row.Installed.InstalledVersion!;Target=row.Catalog.Latest!;
        TechnicalIssues=Array.AsReadOnly(technical.ToArray());HumanImpacts=Array.AsReadOnly(impacts.ToArray());
        OfficialPage=officialPage;CheckedAt=checkedAt;
    }
    public string InstanceKey {get;}
    public string SnapshotFingerprint {get;}
    public UpdateProductGoal Goal {get;}
    public string AppName {get;}
    public string InstalledVersion {get;}
    public ReleaseMetadata Target {get;}
    public IReadOnlyList<CompatibilityTechnicalIssue> TechnicalIssues {get;}
    public IReadOnlyList<CompatibilityNotice> HumanImpacts {get;}
    public CompatibilityImpactCoverage ImpactCoverage=>HumanImpacts.Count==0?CompatibilityImpactCoverage.Unknown:CompatibilityImpactCoverage.Available;
    public Uri? OfficialPage {get;}
    public DateTimeOffset CheckedAt {get;}
    public bool CanExecute=>false;
    public bool Binds(AppRow row,UpdateProductGoal goal,DateTimeOffset now)=>Goal==goal && Target==row.Catalog.Latest
        && SnapshotFingerprint==UpdatePlanningRequest.Fingerprint(row.Installed) && CheckedAt<=now && now-CheckedAt<=TimeSpan.FromMinutes(5)
        && !row.IsStale && !row.Catalog.IdentityConflict && row.Catalog.NativeBinding?.Binds(row.Installed)==true
        && row.Catalog.NativeBinding.SourceId==Target.SourceId && row.Catalog.NativeBinding.PackageId==Target.PackageId
        && row.Catalog.Confidence==MatchConfidence.High && row.Catalog.Outcome==CheckOutcome.Success
        && row.Catalog.CheckedAt<=now && now-row.Catalog.CheckedAt<=TimeSpan.FromMinutes(5)
        && HumanImpacts.All(notice=>CompatibilityDecisionPolicy.IsBoundNotice(notice,row,Target,now));
}

public sealed class CompatibilityDecisionPolicy
{
    // The production default has no human-impact providers. Add one only with a
    // reviewed structured parser and verified release/origin binding.
    private readonly HashSet<string> authoritativeProviders;
    public CompatibilityDecisionPolicy(IEnumerable<string>? authoritativeProviderIds=null)
        =>authoritativeProviders=new(authoritativeProviderIds??[],StringComparer.Ordinal);
    public CompatibilityDecision? Assess(AppRow row,UpdateProductGoal goal,AppUpdatePreparationFailure? failure,
        IEnumerable<CompatibilityNotice> notices,DateTimeOffset now)
    {
        var app=row.Installed;var target=row.Catalog.Latest;
        if(row.IsStale || row.Catalog.IdentityConflict || row.Catalog.Confidence!=MatchConfidence.High || row.Catalog.Outcome!=CheckOutcome.Success
            || !Fresh(row.Catalog.CheckedAt,now,TimeSpan.FromMinutes(5)) || app.ConflictingVersions || app.IdentityEvidenceIncomplete || app.HasConflictingKnownChannels
            || string.IsNullOrWhiteSpace(app.Name) || app.Name.Length>512 || row.Catalog.NativeBinding?.Binds(app)!=true || target is null || !Known(app.InstalledVersion) || !Known(target.Version)
            || goal.VersionKind!=UpdateVersionKind.NativePackage || goal.Version!=target.Version || goal.Channel!=target.Channel
            || target.SourceId!=row.Catalog.NativeBinding.SourceId || target.PackageId!=row.Catalog.NativeBinding.PackageId
            || row.Catalog.Relation!=VersionRelation.Greater || target.Version.Equals(app.InstalledVersion,StringComparison.OrdinalIgnoreCase))return null;
        var refused=failure?.Stage==AppUpdatePreparationStage.NativeApplicability && failure.Steps.Any(step=>
            step.Stage==AppUpdatePreparationStage.NativeApplicability && step.Completed && step.NativeUpdateAvailable==false
            && Fresh(step.At,now,TimeSpan.FromMinutes(5)) && step.NativeDefault is { } available
            && available.SourceId==target.SourceId && available.PackageId==target.PackageId && available.Version==target.Version && available.Channel==target.Channel);
        var impacts=notices.Take(65).Where(n=>ValidNotice(n,row,target,now)).Take(16).ToArray();
        // A changed field alone is not proof that an installer cannot upgrade.
        if(!refused && impacts.Length==0)return null;
        var issues=new List<CompatibilityTechnicalIssue>();
        var installedType=InstallerFamily(app.InstallerType);var availableType=InstallerFamily(target.InstallerType);
        AddDifference(CompatibilityIssueKind.InstallerTechnology,installedType,availableType,
            "The available package uses a different installer technology. A replacement path has not been verified.","Installed inventory and exact package metadata.");
        AddDifference(CompatibilityIssueKind.Architecture,Architecture(app.Architecture),Architecture(target.Architecture),
            "The available package targets a different architecture. Compatibility with this copy has not been verified.","Installed instance and exact package architecture.");
        AddDifference(CompatibilityIssueKind.Scope,Scope(app.Scope),Scope(target.Scope),
            "The available package uses a different installation scope. Updating this copy has not been verified.","Installed instance and exact package scope.");
        if(app.Channel is not null && target.Channel is not null && app.Channel!=target.Channel)
            issues.Add(new(CompatibilityIssueKind.Channel,Channel(app.Channel),Channel(target.Channel),"The available package belongs to a different release channel.","Bound installed channel and exact package channel."));
        if(refused)issues.Add(new(CompatibilityIssueKind.NativeApplicability,app.InstalledVersion!,target.Version,
            "The available package cannot currently be prepared as an update to this installation.","Fresh native applicability result for this source, package, version and channel."));
        var page=ProviderPagePolicy.GetAction(row,now)?.Page??ProductPagePolicy.Sanitize(row,now);
        return new(row,goal,issues,impacts,page,now);
        void AddDifference(CompatibilityIssueKind kind,string? current,string? available,string summary,string evidence)
        {if(current is not null && available is not null && current!=available)issues.Add(new(kind,current,available,summary,evidence));}
    }
    private bool ValidNotice(CompatibilityNotice? notice,AppRow row,ReleaseMetadata target,DateTimeOffset now)
        =>notice?.Binding is not null && authoritativeProviders.Contains(notice.Binding.ProviderId) && IsBoundNotice(notice,row,target,now);
    internal static bool IsBoundNotice(CompatibilityNotice? notice,AppRow row,ReleaseMetadata target,DateTimeOffset now)
    {
        if(notice is null || notice.Binding is null
            || !notice.Binding.Binds(row.Installed) || notice.TargetVersion!=target.Version || notice.TargetChannel!=target.Channel
            || notice.Binding.ReleaseChannel!=target.Channel || !Enum.IsDefined(notice.Kind) || string.IsNullOrWhiteSpace(notice.Summary) || notice.Summary.Length>2048
            || !Fresh(notice.CheckedAt,now,TimeSpan.FromHours(6)) || !OfficialPagePolicy.IsPageUri(notice.SourceUri) || !OfficialPagePolicy.IsPageUri(notice.OfficialPage)
            || notice.SourceUri.IdnHost!=notice.OfficialPage.IdnHost)return false;
        return row.Catalog.Observations.Any(o=>o.Binding==notice.Binding && o.Version==target.Version && o.Binding.ReleaseChannel==target.Channel
            && o.MetadataUri==notice.SourceUri && o.OfficialPage==notice.OfficialPage && o.CheckedAt==notice.CheckedAt && o.IsFresh(now)
            && o.Relation==VersionRelation.Greater)
            && row.Catalog.OfficialPageActions.Any(a=>a.Binding==notice.Binding && a.Page==notice.OfficialPage && a.CheckedAt==notice.CheckedAt);
    }
    private static bool Fresh(DateTimeOffset at,DateTimeOffset now,TimeSpan max)=>at<=now && now-at<=max;
    private static bool Known(string? value)=>!string.IsNullOrWhiteSpace(value)&&value.Length<=256&&!value.Trim().Equals("unknown",StringComparison.OrdinalIgnoreCase);
    private static string? InstallerFamily(string? value)=>value?.ToLowerInvariant() switch{
        "msi" or "wix"=>"MSI","inno"=>"Inno","nullsoft" or "nsis"=>"NSIS","msix" or "appx"=>"MSIX","portable"=>"Portable",_=>null};
    private static string? Architecture(string? value)=>value?.ToLowerInvariant() is "x86" or "x64" or "arm" or "arm64"?value.ToLowerInvariant():null;
    private static string? Scope(string? value)=>value is "user" or "machine"?value:null;
    private static string Channel(string value)=>value.Length==0?"Default":value;
}

public sealed record CompatibilityDecisionPresentation(string Heading,string Versions,IReadOnlyList<string> Paragraphs,string ImpactText,string KeepLabel,string ReviewLabel)
{
    public static CompatibilityDecisionPresentation Create(CompatibilityDecision decision)
        =>new($"{decision.AppName} needs a choice",$"Your version: {decision.InstalledVersion} · Available: {decision.Target.Version}",
            Array.AsReadOnly(decision.TechnicalIssues.Select(x=>x.Summary).Concat(decision.HumanImpacts.Select(x=>x.Summary)).ToArray()),
            decision.HumanImpacts.Count==0?"Compatibility impacts on your files and features are unknown. Review the publisher's guidance before changing versions.":"Other compatibility impacts are unknown. Review the publisher's guidance before changing versions.",
            decision.InstalledVersion.Length<=24?$"Keep {decision.InstalledVersion}":"Keep this version",decision.Target.Version.Length<=24?$"Review version {decision.Target.Version}":"Review version");
}
