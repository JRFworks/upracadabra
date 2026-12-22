using Upracadabra.Core.Inventory;
namespace Upracadabra.Core.AppUpdates;

public enum UpdateReconciliationState
{
    InvalidEvidence, OperationUnresolved, FreshInventoryRequired, RegistrationMissing,
    AmbiguousRegistration, RegistrationUnchanged, RegistrationChanged
}

// Observation classification only. Neither a healthy-installation proof nor an execution receipt.
public sealed class UpdateReconciliationRequest
{
    public UpdateReconciliationRequest(InstalledApp original,DateTimeOffset potentialMutationAt,DateTimeOffset? terminalAt)
    {
        ArgumentNullException.ThrowIfNull(original);
        Original=original with {
            Origins=original.Origins is null?null!:Array.AsReadOnly(original.Origins.ToArray()),
            ObservedVersions=original.ObservedVersions is null?null!:Array.AsReadOnly(original.ObservedVersions.ToArray()) };
        PotentialMutationAt=potentialMutationAt;TerminalAt=terminalAt;
    }
    public InstalledApp Original {get;}
    public DateTimeOffset PotentialMutationAt {get;}
    public DateTimeOffset? TerminalAt {get;}
}
public sealed class UpdateReconciliationAssessment
{
    internal UpdateReconciliationAssessment(UpdateReconciliationState state,string reason,string? observedVersion=null)
    {State=state;Reason=reason;ObservedVersion=observedVersion;}
    public UpdateReconciliationState State {get;}
    public string Reason {get;}
    public string? ObservedVersion {get;}
    public bool CanResumeRouting=>false;
    public bool CanDeclareUpdated=>false;
}
public static class UpdateReconciliationPolicy
{
    public static UpdateReconciliationAssessment Assess(UpdateReconciliationRequest request,InventorySnapshot? inventory,
        DateTimeOffset now,CancellationToken cancellationToken=default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if(request is null || !ValidOriginal(request.Original) || request.PotentialMutationAt==default
            || request.PotentialMutationAt>now || request.TerminalAt is { } invalidEnd && (invalidEnd<request.PotentialMutationAt || invalidEnd>now))
            return new(UpdateReconciliationState.InvalidEvidence,"The original installation or attempt timing is unresolved.");
        if(request.TerminalAt is not { } terminal)
            return new(UpdateReconciliationState.OperationUnresolved,"The previous operation may still be running. Reconciliation is required.");
        if(inventory?.Apps is null || inventory.CoverageWarnings is null || inventory.CoverageWarnings.Count!=0
            || inventory.Apps.Count>10000 || inventory.ObservedAt<terminal || inventory.ObservedAt>now || now-inventory.ObservedAt>TimeSpan.FromMinutes(5))
            return new(UpdateReconciliationState.FreshInventoryRequired,"A complete fresh inventory after the operation finishes is required.");
        var original=request.Original;var key=InstalledInstanceKey.For(original);InstalledApp? current=null;var matches=0;
        foreach(var app in inventory.Apps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if(app is null || string.IsNullOrWhiteSpace(app.Identity))
                return new(UpdateReconciliationState.FreshInventoryRequired,"The inventory contains unresolved registration evidence.");
            if(InstalledInstanceKey.For(app)!=key)
            {
                // Missing discriminator facts are not proof that this is another copy.
                // Match only collector/native identity or registration witnesses, never name.
                if(PotentiallyCorresponds(app,original) && !ResolvedDiscriminator(app))
                    return new(UpdateReconciliationState.FreshInventoryRequired,"Potentially matching registration evidence is incomplete. A fresh complete inventory is required.");
                continue;
            }
            if(++matches>1)return new(UpdateReconciliationState.AmbiguousRegistration,"More than one registration matches the original discriminator.");
            current=app;
        }
        if(current is null)return new(UpdateReconciliationState.RegistrationMissing,"The original registration was not found. A replacement relationship is not established.");
        if(!ValidOriginal(current) || !Same(current.ProductCode,original.ProductCode) || !Same(current.PackageFamilyName,original.PackageFamilyName)
            || current.Scope!=original.Scope || current.Architecture!=original.Architecture || current.Channel!=original.Channel)
            return new(UpdateReconciliationState.AmbiguousRegistration,"The matching registration does not retain unambiguous original-copy evidence.");
        var unchanged=UpdatePlanningRequest.Fingerprint(current)==UpdatePlanningRequest.Fingerprint(original);
        return new(unchanged?UpdateReconciliationState.RegistrationUnchanged:UpdateReconciliationState.RegistrationChanged,
            unchanged?"The collected registration is unchanged. File health and safe fallback are not established."
                :"Collected registration facts changed. The expected update and safe fallback are not established.",current.InstalledVersion);
    }
    private static bool PotentiallyCorresponds(InstalledApp current,InstalledApp original)
        =>Same(current.Identity,original.Identity) || SameKnown(current.ProductCode,original.ProductCode)
            || SameKnown(current.PackageFamilyName,original.PackageFamilyName)
            || current.IdentityEvidence.Any(w=>original.IdentityEvidence.Any(old=>w.Kind==old.Kind && SameKnown(w.Key,old.Key)));
    private static bool SameKnown(string? left,string? right)=>Text(left,512) && Text(right,512) && Same(left,right);
    private static bool ResolvedDiscriminator(InstalledApp app)
    {
        if(app.IdentityEvidenceIncomplete || app.Scope is not ("user" or "machine")
            || app.Architecture is not ("x86" or "x64" or "arm64" or "neutral"))return false;
        var registrations=app.IdentityEvidence.Where(w=>w.Kind is "registry" or "winget-arp" or "msix" or "winget-msix").ToArray();
        return registrations.Length>0 && registrations.All(w=>Text(w.Key,512) && w.Scope==app.Scope
            && (w.Kind is "registry"?w.View is "32" or "64":w.Kind is "msix" or "winget-msix"?Text(w.FullName,512):true));
    }
    private static bool Same(string? left,string? right)=>StringComparer.OrdinalIgnoreCase.Equals(left,right);
    private static bool Text(string? value,int limit=256)=>!string.IsNullOrWhiteSpace(value) && value.Length<=limit;
    // Native installed-aware execution can identify an exact registration without reporting CPU architecture.
    // Persistence preserves null; it does not authorize generic routing, success or reconciliation clearing.
    public static bool CanPersistNativeOriginal(InstalledApp app)=>ValidOriginal(app,true);
    private static bool ExactNativeRegistration(InstalledApp app)
    {
        if(app.IdentityEvidence.Any(w=>w.Kind is not ("registry" or "winget-arp" or "msi")))return false;
        var registrations=app.IdentityEvidence.Where(w=>w.Kind is "registry" or "winget-arp").Select(UpdateAttemptScopePolicy.CanonicalRegistration).ToArray();
        if(registrations.Length==0||!registrations.All(w=>w.Kind=="registry"&&w.Scope==app.Scope&&w.View is "32" or "64"
            &&Text(w.Key,512)&&!w.Key.Any(c=>char.IsControl(c)||c is '/' or '\\')))return false;
        if(registrations.Select(w=>(w.Key.ToUpperInvariant(),w.Scope,w.View)).Distinct().Count()!=1)
            return InventoryReader.HasExactSharedUserRegistration(app);
        var supplemental=app.IdentityEvidence.Where(w=>w.Kind=="msi").ToArray();
        if(supplemental.Length==0)return true;
        // Only the collector's reviewed installed KeePassXC machine family may corroborate this exact tuple.
        // An MSI witness never substitutes for registry/ARP identity or supplies CPU architecture.
        if(supplemental.Length!=1||app.Scope!="machine"||!Guid.TryParse(app.ProductCode,out var product)
            ||app.Name!="KeePassXC"||app.Publisher!="KeePassXC Team")return false;
        var msi=supplemental[0];
        return msi.ProductState==5&&msi.Scope==app.Scope&&msi.Name==app.Name&&msi.Publisher==app.Publisher
            &&Same(msi.Version,app.InstalledVersion)&&Guid.TryParse(msi.Key,out var key)&&key==product
            &&Guid.TryParse(msi.UpgradeCode,out var family)&&family==Guid.Parse(Upracadabra.Core.Providers.IndependentIdentityRules.KeePassUpgradeCode)
            &&registrations.All(w=>Guid.TryParse(w.Key,out var registered)&&registered==product
                &&w.Name==app.Name&&w.Publisher==app.Publisher&&Same(w.Version,app.InstalledVersion));
    }

    // A localized display publisher is optional only when the OS package witness and
    // WinGet installed witness identify the same exact current-user MSIX registration.
    private static bool ExactNativePackagedRegistration(InstalledApp app)
    {
        if(app.Scope!="user"||app.ProductCode is not null||!Text(app.PackageFamilyName,512)
            ||app.IdentityEvidence.Any(w=>w.Kind is not ("msix" or "winget-msix")))return false;
        var local=app.IdentityEvidence.Where(w=>w.Kind=="msix").ToArray();var native=app.IdentityEvidence.Where(w=>w.Kind=="winget-msix").ToArray();
        if(local.Length!=1||native.Length!=1)return false;
        var os=local[0];var catalog=native[0];var family=app.PackageFamilyName!;var separator=family.LastIndexOf('_');
        if(separator<1||separator==family.Length-1||!Text(os.PublisherIdentity,512)||!Text(os.Publisher,512)
            ||os.Scope!=app.Scope||os.Architecture!=app.Architecture||!Same(os.Key,family)||os.Version!=app.InstalledVersion
            ||!Same(os.Name,family[..separator])||!Same(os.FullName,$"{os.Name}_{os.Version}_{os.Architecture}__{family[(separator+1)..]}"))return false;
        return catalog.Scope is "unknown" or "user"&&Same(catalog.Key,"MSIX\\"+os.FullName)&&Same(catalog.FullName,os.FullName)
            &&catalog.Version==app.InstalledVersion&&(catalog.Architecture is null||catalog.Architecture==app.Architecture);
    }

    private static bool ValidOriginal(InstalledApp app,bool allowNativeUnknownArchitecture=false)=>Text(app.Identity) && Text(app.Name,512) && (Text(app.Publisher,512)||allowNativeUnknownArchitecture&&string.IsNullOrEmpty(app.Publisher)&&ExactNativePackagedRegistration(app))
        && Text(app.InstalledVersion) && !app.InstalledVersion!.Equals("unknown",StringComparison.OrdinalIgnoreCase)
        && app.Scope is "user" or "machine" && (app.Architecture is "x86" or "x64" or "arm64" or "neutral"
            ||allowNativeUnknownArchitecture&&app.Architecture is null&&ExactNativeRegistration(app)) && app.Channel is {Length:<=256} && !app.Channel.Any(char.IsControl)
        && !app.ConflictingVersions && !app.IdentityEvidenceIncomplete && !app.HasConflictingKnownChannels
        && app.InstanceCorrelation is not {IsBounded:false}
        && (Text(app.ProductCode) || Text(app.PackageFamilyName))
        && (app.ProductCode is null || Text(app.ProductCode)) && (app.PackageFamilyName is null || Text(app.PackageFamilyName))
        && app.Origins is {Count:>0 and <=32} && app.Origins.All(x=>Text(x,512))
        && app.ObservedVersions is {Count:<=32} && app.ObservedVersions.All(x=>x is null || x.Length<=256)
        && app.IdentityEvidence.Count>0 && app.IdentityEvidence.Any(w=>Text(w.Key,512)
            && (w.Kind is "registry" && w.Scope==app.Scope && w.View is "32" or "64"
                || w.Kind is "winget-arp" && w.Scope==app.Scope
                || w.Kind is "msix" or "winget-msix" && w.Scope==app.Scope && Text(w.FullName,512)));

}
