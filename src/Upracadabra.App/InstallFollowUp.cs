using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;

namespace Upracadabra.App;

// A read-only projection of unresolved attempts. It can narrow a queue, never
// clear a receipt, grant consent, or select an installer.
internal static class InstallFollowUp
{
    public static PreviousUpdate For(AppRow row, UpdateJournalReadResult? journal,
        DateTimeOffset now, TimeSpan uptime)
    {
        if (journal is null || row.IsStale || row.Status != AppStatus.UpdateAvailable)
            return PreviousUpdate.None;
        var gate = UpdateAttemptScopePolicy.Assess(journal, row.Installed);
        if (gate.CanStart) return PreviousUpdate.None;
        if (gate.GlobalUncertainty) return PreviousUpdate.ReviewIndividually;

        var matching = journal.Attempts.Where(a => a.CompletionEvidence == UpdateCompletionEvidence.NativeOperationCompleted
            && UpdateAttemptScopePolicy.PossiblySameInstance(a.Original, row.Installed)).Take(2).ToArray();
        if (matching is not [var previous] || previous.TerminalAt is not { } ended || ended > now
            || previous.Target is not { AdapterId: "winget", SourceId: ManifestResolver.PublicSourceId,
                ExecutionAuthority: UpdateExecutionAuthority.NativeInstalledBinding } target
            || row.Catalog.Latest is not { } release || release.PackageId != target.PackageId
            || release.SourceId != target.SourceId || release.Channel != target.Goal.Channel
            || row.Catalog.InstalledCopy is not { UpdateAssessment: { } assessment } copy
            || !assessment.Binds(row.Installed, copy, release, now) || assessment.ObservedAt < ended
            || InstalledInstanceKey.For(row.Installed) != InstalledInstanceKey.For(previous.Original)
            || row.Installed.Architecture != previous.Original.Architecture
            || row.Installed.Scope != previous.Original.Scope)
            return PreviousUpdate.ReviewIndividually;

        // A later target is independent only after the same installation was
        // observed at or beyond the earlier one by its native version comparison.
        if (row.Installed.InstalledVersion != previous.Original.InstalledVersion
            && assessment.InstalledAtOrBeyond(release with { Version = target.PackageVersion }))
            return PreviousUpdate.None;

        if (previous.NativeOutcome is { Status: "Ok", HResult: null or 0,
            InstallerCode: null or 0 or 3010 or 1641, RestartReported: true } && now - ended < uptime)
            return PreviousUpdate.Restart;
        return PreviousUpdate.ReviewIndividually;
    }
}
