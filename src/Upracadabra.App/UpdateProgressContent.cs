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

    private void Tick() => Elapsed.Text = $"{(int)watch.Elapsed.TotalMinutes}:{watch.Elapsed.Seconds:00} elapsed";

    internal void Update(AppRow row, int position, int total, AppUpdateProgress progress, bool cancelRequested, bool canStop, bool motion)
    {
        if (Checking) return;
        if (!ReferenceEquals(current, row))
        {
            current = row;
            Card.Content = UpdateAppCard.InProgress(row);
        }
        Heading.Text = total > 1 ? "Updating apps" : "Updating app";
        Item.Text = total > 1 ? $"{position} of {total}" : "";
        var phase = progress.Phase switch
        {
            AppUpdatePhase.Preparing => "Preparing update…",
            AppUpdatePhase.Queued => "Waiting to start…",
            AppUpdatePhase.Downloading => "Downloading…",
            AppUpdatePhase.Installing => "Installing…",
            AppUpdatePhase.PostInstall => "Checking installed version…",
            _ => "Finishing up…"
        };
        Stop.Content = progress.CanCancel ? "Cancel" : "Stop after this app";
        Stop.Visibility = canStop ? Visibility.Visible : Visibility.Collapsed;
        Stop.IsEnabled = canStop && !cancelRequested;
        Guidance.Text = cancelRequested ? "Wait for the current step to finish."
            : progress.Phase == AppUpdatePhase.Installing ? "Windows may ask for permission."
            : "You can hide this window and keep working.";
        var percent = progress.Phase is AppUpdatePhase.Downloading or AppUpdatePhase.Installing
            && progress.Percent is >= 0 and <= 100 ? progress.Percent : null;
        ShowPhase(cancelRequested ? progress.CanCancel ? "Canceling…" : "Stopping after this app…" : phase, percent, motion);
    }

    internal void CheckInstallations(bool motion)
    {
        Checking = true;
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
        timer.Stop();
        watch.Stop();
        SetMotion(false);
    }
}
