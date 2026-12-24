using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Store;

namespace Upracadabra.App;

public enum UpdateSource { All, WinGet, Store, Publisher, Other }

// A plan is a view of the current scan. It never authorizes an installation.
// The review coordinator must still prepare and confirm every exact target.
public sealed class UpdatePlan
{
    internal UpdatePlan(IReadOnlyList<AppRow> visible, HashSet<AppRow> eligible, IReadOnlySet<string> omitted)
    {
        Eligible = visible.Where(eligible.Contains).ToArray();
        var separate = visible.Where(r => !eligible.Contains(r)).ToArray();
        OrderedRows = Eligible.Concat(separate).ToArray();
        FirstSeparate = separate.FirstOrDefault();
        SeparateHeading = !separate.Any(r => r.Status == AppStatus.UnknownVersion) ? "Update separately"
            : separate.All(r => r.Status == AppStatus.UnknownVersion) ? "Check manually" : "Review separately";
        Selected = BatchUpdateCoordinator.OrderForConfirmation(Eligible.Where(r => !omitted.Contains(MainWindowViewModel.RowKey(r))));
    }

    public IReadOnlyList<AppRow> Eligible { get; }
    public IReadOnlyList<AppRow> Selected { get; }
    public IReadOnlyList<AppRow> OrderedRows { get; }
    public AppRow? FirstSeparate { get; }
    public bool HasGroups => Eligible.Count > 0 && SeparateCount > 0;
    public string SeparateHeading { get; }
    public int SeparateCount => OrderedRows.Count - Eligible.Count;
    public bool CanInclude(AppRow row) => Eligible.Contains(row, ReferenceEqualityComparer.Instance);
    public bool Includes(AppRow row) => Selected.Contains(row, ReferenceEqualityComparer.Instance);
}

public sealed partial class MainWindowViewModel
{
    private UpdateSource sourceFilter;
    private readonly HashSet<string> omitted = new(StringComparer.Ordinal);
    private UpdatePlan? plan;

    public UpdateSource SourceFilter
    {
        get => sourceFilter;
        set
        {
            if (value == sourceFilter) return;
            sourceFilter = value;
            Changed();
            Changed(nameof(VisibleApps));
            Changed(nameof(EmptyMessage));
            Changed(nameof(HasVisibleSelection));
        }
    }

    internal static UpdateSource SourceOf(AppRow row, DateTimeOffset now)
    {
        if (StorePreferencePolicy.GetOpinion(row, now) is StoreCheckOutcome.Current or StoreCheckOutcome.UpdateAvailable)
            return UpdateSource.Store;
        if (row.OwnRelease is not null || row.Catalog.PythonSetup is not null || row.Catalog.VendorTarget is not null ||
            RowPresentation.UsesCreativeCloud(row, now)) return UpdateSource.Publisher;
        if (RowPresentation.CanReviewHere(row, now)) return UpdateSource.WinGet;
        if (row.Catalog.DisplayLatest is { Binding.ProviderId: not "winget" } || RowPresentation.HasPageAction(row, now))
            return UpdateSource.Publisher;
        return row.Catalog is { Latest.SourceId: ManifestResolver.PublicSourceId, Confidence: MatchConfidence.High, IdentityConflict: false }
            ? UpdateSource.WinGet : UpdateSource.Other;
    }

    public UpdatePlan Plan => plan ??= BuildPlan();
    public IReadOnlyList<AppRow> GridRows => UpdatesOnly ? Plan.OrderedRows : VisibleApps;

    private UpdatePlan BuildPlan()
    {
        if (!UpdatesOnly || ShowingSavedList || snapshot is null)
            return new([], new(ReferenceEqualityComparer.Instance), omitted);

        // An ambiguous installation key cannot stand for two different approvals.
        var duplicates = snapshot.Rows.GroupBy(RowKey, StringComparer.Ordinal)
            .Where(g => g.Skip(1).Any()).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var eligible = new HashSet<AppRow>(AutomaticUpdateQueue.Where(r => !duplicates.Contains(RowKey(r))), ReferenceEqualityComparer.Instance);
        return new(VisibleApps, eligible, omitted);
    }

    internal void IncludeInPlan(AppRow? row, bool include)
    {
        if (!UpdatesOnly || !AreUpdateActionsEnabled || RefreshOperationActive || row is not null && !Plan.CanInclude(row)) return;
        foreach (var item in row is null ? Plan.Eligible : [row])
        {
            if (include) omitted.Remove(RowKey(item));
            else omitted.Add(RowKey(item));
        }
        plan = null;
        Changed(nameof(Plan));
    }

    internal IReadOnlyList<AppRow> ResolvePlan(UpdatePlan displayed)
    {
        ReevaluateFreshness();
        if (!AreUpdateActionsEnabled || RefreshOperationActive || !ReferenceEquals(displayed, Plan)) return [];
        var current = BuildPlan();
        // A release can expire between display and the click. Never substitute
        // another offer, add rows, or silently reduce a request to a single app.
        if (current.Selected.SequenceEqual(displayed.Selected, ReferenceEqualityComparer.Instance))
            return current.Selected;
        Changed(nameof(VisibleApps));
        return [];
    }
}
