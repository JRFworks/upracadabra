using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;

namespace Upracadabra.App;

internal partial class UpdateProgressContent : UserControl
{
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private AppRow? current;
    private bool moving;
    private bool unknown;
    private AppUpdateProgress? lastProgress;
    private TimeSpan changedAt;
    private bool stopping;
    private bool showingHint;
    internal Action? PromptHint { get; set; }
    internal bool ShowingHint => showingHint;

    public double PreferredWidth => 606;
    public double PreferredHeight => double.NaN;
    internal bool Hidden { get; set; }
    internal bool Checking { get; private set; }

    internal UpdateProgressContent(Action cancel, Action hide)
    {
        InitializeComponent();
        Stop.Click += (_,_) => cancel();
        HideButton.Click += (_,_) => hide();
        timer.Tick += (_,_) => Tick();
        Tick();
        timer.Start();
    }

    private readonly List<TextBlock> positions = [];
    private int activeIndex = -1;

    internal void UsePanelLayout(bool docked)
    {
        Heading.FontSize = docked ? 18 : 22;
        Grid.SetRow(Buttons, docked ? 1 : 0);
        Buttons.Margin = docked ? new(0, 5, 0, 0) : new(0);
        foreach (var button in new[] { Stop, HideButton })
        {
            button.MinHeight = docked ? 34 : 42;
            button.Padding = docked ? new(9, 5, 9, 5) : new(18, 10, 18, 10);
            button.FontSize = docked ? 13 : 14;
        }
    }

    internal void SetQueue(IReadOnlyList<AppRow> approved)
    {
        if (approved.Count < 2) return;
        QueueArea.Visibility = Visibility.Visible;
        QueueSpace.Height = new(0.8, GridUnitType.Star);
        foreach (var row in approved)
        {
            var line = new DockPanel { Margin = new(0, 3, 6, 3) };
            var status = new TextBlock { Text = "Queued", FontSize = 12, Margin = new(6, 0, 0, 0) };
            status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            positions.Add(status);
            DockPanel.SetDock(status, Dock.Right);
            line.Children.Add(status);
            var name = RowPresentation.Title(row, DateTimeOffset.UtcNow);
            line.Children.Add(new TextBlock { Text = name, ToolTip = name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            Queue.Children.Add(line);
        }
        double lastOffset = 0;
        void Pause() { if (QueueScroll.ScrollableHeight > 0) Follow.Visibility = Visibility.Visible; }
        QueueScroll.ScrollChanged += (_, args) =>
        {
            if (QueueScroll.IsVisible && args.ExtentHeight > 0 && args.ViewportHeight > 0)
                lastOffset = args.VerticalOffset;
        };
        QueueScroll.Loaded += (_, _) =>
        {
            if (Follow.Visibility == Visibility.Visible) QueueScroll.ScrollToVerticalOffset(lastOffset);
            else RevealCurrent();
        };
        QueueScroll.PreviewMouseWheel += (_, _) => Pause();
        QueueScroll.PreviewMouseDown += (_, _) => Pause();
        QueueScroll.PreviewKeyDown += (_, _) => Pause();
        Follow.Click += (_, _) => { Follow.Visibility = Visibility.Hidden; RevealCurrent(); };
    }

    private void RevealCurrent()
    {
        if (activeIndex < 0 || activeIndex >= positions.Count || Follow.Visibility == Visibility.Visible || !QueueScroll.IsVisible) return;
        positions[activeIndex].BringIntoView();
    }

    private void MarkCurrent(int index)
    {
        if (index < 0 || index >= positions.Count || activeIndex == index) return;
        // Passing an item can also mean skipped or failed. Only results can say "Updated".
        if (activeIndex >= 0)
        {
            positions[activeIndex].Text = "Processed";
            positions[activeIndex].SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        }
        activeIndex = index;
        positions[index].Text = "Current";
        positions[index].SetResourceReference(TextBlock.ForegroundProperty, "Gold");
        RevealCurrent();
    }

    private void Tick()
    {
        Elapsed.Text = $"{(int)watch.Elapsed.TotalMinutes}:{watch.Elapsed.Seconds:00} elapsed";
        CheckWait(watch.Elapsed - changedAt);
    }

    // A pause can be a slow installer. It is never proof a prompt exists.
    // Use the panel's elapsed timer, including while the panel is hidden.
    internal void CheckWait(TimeSpan idle)
    {
        if (Checking || stopping || showingHint || idle < TimeSpan.FromSeconds(8)
            || lastProgress is not ({ Phase: AppUpdatePhase.Queued or AppUpdatePhase.Installing }
                or { Phase: AppUpdatePhase.Downloading, Percent: 100 })) return;
        showingHint = true;
        var python = current?.Catalog.PythonSetup is not null || current?.Catalog.Latest?.PackageId == PythonWinGetPolicy.Package;
        Guide((python && lastProgress.Phase == AppUpdatePhase.Installing ? "Python Setup can take several minutes. " : "")
            + "Look for a flashing shield on the taskbar or press Alt+Tab. Check the publisher before approving.");
        PromptHint?.Invoke();
    }

    private void Guide(string message)
    {
        if (Guidance.Text == message) return;
        Guidance.Text = message;
        UIElementAutomationPeer.CreatePeerForElement(Guidance)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    // WinGet can report 100% before the installer even receives consent.
    // A terminal fraction is not a completion signal. Use the same display
    // rule for the modal and the inline banner, including rounded values.
    internal static double? VisiblePercent(AppUpdateProgress progress) =>
        progress is { Phase: AppUpdatePhase.Downloading or AppUpdatePhase.Installing, Percent: >= 0 and < 100 }
            ? Math.Floor(progress.Percent.Value) : null;

    internal static string PhaseLabel(AppUpdateProgress progress) => progress.Phase switch
    {
        AppUpdatePhase.Preparing => "Preparing update…",
        AppUpdatePhase.ApprovalRequested => "Windows approval requested",
        AppUpdatePhase.Queued => "Waiting to start…",
        AppUpdatePhase.Downloading when progress.Percent == 100 => "Download complete. Waiting for the installer…",
        AppUpdatePhase.Downloading => "Downloading…",
        AppUpdatePhase.Installing => "Installing…",
        AppUpdatePhase.PostInstall => "Checking installed version…",
        _ => "Finishing up…"
    };

    internal void Update(AppRow row, int position, int total, AppUpdateProgress progress, bool cancelRequested, bool canStop, bool motion)
    {
        if (Checking) return;
        if (!ReferenceEquals(current, row) || lastProgress != progress || stopping != cancelRequested)
        {
            changedAt = watch.Elapsed;
            lastProgress = progress;
            stopping = cancelRequested;
            showingHint = false;
        }
        if (!ReferenceEquals(current, row))
        {
            current = row;
            Card.Content = UpdateAppCard.InProgress(row);
        }
        Heading.Text = total > 1 ? "Updating apps" : "Updating app";
        Item.Text = total > 1 ? $"{position} of {total}" : "";
        MarkCurrent(position - 1);
        var phase = PhaseLabel(progress);
        Stop.Content = progress.CanCancel ? "Cancel" : "Stop after this app";
        Stop.Visibility = canStop ? Visibility.Visible : Visibility.Collapsed;
        Stop.IsEnabled = canStop && !cancelRequested;
        if (!showingHint) Guide(cancelRequested ? "Wait for the current step to finish."
            : progress.Phase == AppUpdatePhase.ApprovalRequested ? "Review the Windows prompt. Choose No to decline."
            : row.Catalog.DisplayLatest?.LocalSetupVerified == true && progress.Phase == AppUpdatePhase.Installing
                ? $"Follow {RowDetailsFormatter.SetupName(row)}. Windows may ask for permission."
            : row.Catalog.PythonSetup is not null && progress.Phase == AppUpdatePhase.Installing
                ? "Follow Python Setup. Windows may ask for approval more than once."
            : progress.Phase == AppUpdatePhase.Installing || progress is { Phase: AppUpdatePhase.Downloading, Percent: 100 }
                ? "Windows may ask for permission." : "You can hide this window and keep working.");
        var percent = VisiblePercent(progress);
        ShowPhase(cancelRequested ? progress.CanCancel ? "Canceling…" : "Stopping after this app…" : phase, percent, motion);
    }

    internal void CheckInstallations(bool motion)
    {
        Checking = true;
        QueueArea.Visibility = Visibility.Collapsed;
        QueueSpace.Height = new(0);
        showingHint = false;
        bool batch = Item.Text.Length > 0;
        Heading.Text = batch ? "Checking installed versions" : "Checking installed version";
        if (batch) Card.Content = null;
        Item.Text = "";
        Stop.Visibility = Visibility.Visible;
        Stop.IsEnabled = true;
        Stop.Content = "Stop checking";
        Guidance.Text = "Stop now and you’ll need to check again later.";
        ShowPhase("Refreshing your app list…", null, motion);
    }

    private void ShowPhase(string phase, double? percent, bool motion)
    {
        if (Status.Text != phase)
        {
            Status.Text = phase;
            UIElementAutomationPeer.CreatePeerForElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        Percent.Text = percent is { } value ? $"{value:0}%" : "";
        unknown = percent is null;
        Progress.Value = percent ?? 0;
        Progress.IsIndeterminate = unknown;
        AutomationProperties.SetItemStatus(Progress, unknown ? phase : Percent.Text);
        SetMotion(motion);
    }

    internal void SetMotion(bool enabled)
    {
        var next = enabled && unknown && !Hidden;
        if (moving == next) return;
        moving = next;
        Beam.Visibility = moving ? Visibility.Visible : Visibility.Collapsed;
        var animation = new DoubleAnimation(-120, 552, TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(animation, 30);
        Sweep.BeginAnimation(TranslateTransform.XProperty, moving ? animation : null);
    }

    internal void Finish()
    {
        PromptHint = null;
        stopping = true;
        timer.Stop();
        watch.Stop();
        SetMotion(false);
    }
}
