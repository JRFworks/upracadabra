using Upracadabra.Core.Inventory;
namespace Upracadabra.Core.AppUpdates;
public sealed record UpdateAttemptGate(bool CanStart,bool GlobalUncertainty);
public static class UpdateAttemptScopePolicy
{
    public static UpdateAttemptGate Assess(UpdateJournalReadResult? read,InstalledApp? requested=null)
    {
        if(read is null||!Enum.IsDefined(read.State)||read.State==UpdateJournalState.Unavailable
            ||read.Attempts.Count>257||read.Attempts.Select(x=>x.Id).Distinct().Count()!=read.Attempts.Count)return new(false,true);
        if(read.State==UpdateJournalState.Clear)return new(read.Attempts.Count==0,read.Attempts.Count!=0);
        if(read.Attempts.Count==0)return new(false,true);
        foreach(var attempt in read.Attempts)
        {
            if(attempt.Id==Guid.Empty||attempt.TerminalAt is null||!Enum.IsDefined(attempt.CompletionEvidence)
                ||attempt.CompletionEvidence==UpdateCompletionEvidence.Unknown)return new(false,true);
        }
        foreach(var attempt in read.Attempts)
        {
            if(attempt.CompletionEvidence==UpdateCompletionEvidence.NoMutation)continue;
            if(requested is null||PossiblySameInstance(attempt.Original,requested))return new(false,false);
        }
        return new(true,false);
    }
    public static bool PossiblySameInstance(InstalledApp original,InstalledApp current)
    {
        if(string.IsNullOrWhiteSpace(current.Identity)||current.IdentityEvidenceIncomplete)return true;
        var oldRoots=OwnerRoots(original).ToArray();var roots=OwnerRoots(current).ToArray();
        if(oldRoots.Any(x=>roots.Any(y=>Same(x,y))))return true;
        if(KnownScope(original.Scope)&&KnownScope(current.Scope)&&original.Scope!=current.Scope)return false;
        if(KnownSame(original.PackageFamilyName,current.PackageFamilyName))return true;
        var old=Registrations(original).ToArray();var now=Registrations(current).ToArray();
        if(old.Any(a=>now.Any(b=>Same(a.Key,b.Key)&&CompatibleScope(a.Scope,b.Scope)&&CompatibleView(a,b))))return true;
        // Fully known, disjoint registration tuples establish separate copies, even
        // when a catalog identity or ProductCode labels more than one registration.
        if(old.Length>0&&now.Length>0&&old.All(Resolved)&&now.All(Resolved))return false;
        return Same(original.Identity,current.Identity)||KnownSame(original.ProductCode,current.ProductCode)
            ||KnownSame(original.PackageFamilyName,current.PackageFamilyName);
    }
    private static IEnumerable<string> OwnerRoots(InstalledApp app)
    {
        if(app.InstanceCorrelation is {IsBounded:true} relation)yield return relation.OwnerRoot.Replace('/','\\').TrimEnd('\\');
        foreach(var w in app.IdentityEvidence)if(!string.IsNullOrWhiteSpace(w.PayloadRoot))yield return w.PayloadRoot.Replace('/','\\').TrimEnd('\\');
    }
    private static IEnumerable<InstalledIdentityEvidence> Registrations(InstalledApp app)=>app.IdentityEvidence
        .Where(w=>w.Kind is "registry" or "winget-arp" or "msix" or "winget-msix").Select(CanonicalRegistration);
    internal static InstalledIdentityEvidence CanonicalRegistration(InstalledIdentityEvidence witness)
    {
        if(witness.Kind!="winget-arp"||!KnownScope(witness.Scope))return witness;
        var parts=witness.Key.Split('\\');
        if(parts.Length!=4||!Same(parts[0],"ARP")||!Same(parts[1],witness.Scope=="machine"?"Machine":"User")
            ||!Same(parts[2],"X86")&&!Same(parts[2],"X64")||string.IsNullOrWhiteSpace(parts[3])
            ||parts[3].Length>512||parts[3].Any(c=>char.IsControl(c)||c is '/' or '\\'))return witness;
        var view=Same(parts[2],"X86")?"32":"64";
        if(witness.View is not (null or "")&&witness.View!=view)return witness;
        // ARP's X86/X64 token describes the registry view, not installed architecture.
        return witness with{Kind="registry",Key=parts[3],View=view};
    }
    private static bool Resolved(InstalledIdentityEvidence w)=>KnownScope(w.Scope)&&!string.IsNullOrWhiteSpace(w.Key)
        &&(w.Kind is "registry"?w.View is "32" or "64":w.Kind is "msix" or "winget-msix"?!string.IsNullOrWhiteSpace(w.FullName):false);
    private static bool CompatibleView(InstalledIdentityEvidence a,InstalledIdentityEvidence b)
        => !(a.View is "32" or "64"&&b.View is "32" or "64")||a.View==b.View;
    private static bool CompatibleScope(string? a,string? b)=>!KnownScope(a)||!KnownScope(b)||a==b;
    private static bool KnownScope(string? scope)=>scope is "user" or "machine";
    private static bool KnownSame(string? a,string? b)=>!string.IsNullOrWhiteSpace(a)&&!string.IsNullOrWhiteSpace(b)&&Same(a,b);
    private static bool Same(string? a,string? b)=>StringComparer.OrdinalIgnoreCase.Equals(a,b);
}
