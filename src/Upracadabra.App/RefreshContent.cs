using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Upracadabra.Core.Refresh;

namespace Upracadabra.App;

internal sealed class RefreshContent : UserControl
{
    internal readonly TextBlock Phase = new() { TextWrapping = TextWrapping.Wrap, FontSize = 15 };
    internal readonly Button CancelButton = new() { Content = "Cancel", MinWidth = 92 };
    private readonly TextBlock elapsed = new() { FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock activity = new() { FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock count = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new(12,0,0,0) };
    private readonly StackPanel preview = new() { Visibility = Visibility.Collapsed, Margin = new(0,12,0,0) };
    private IReadOnlyList<DesktopPreviewItem>? pending;
    private TimeSpan showAfter;
    private readonly Border fill = new() { CornerRadius = new(3), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly Grid track = new() { Height = 6, ClipToBounds = true, Margin = new(0,12,0,9) };
    private readonly TranslateTransform sweep = new(-110,0);
    private readonly Border beam;
    private readonly Func<ScanTally?> read;
    private readonly Stopwatch watch = Stopwatch.StartNew();
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(200) };
    public double PreferredWidth => 474;
    public double PreferredHeight => double.NaN;
    internal bool MotionRunning { get; private set; }

    internal RefreshContent(Action cancel, Func<ScanTally?>? progress = null)
    {
        read = progress ?? (() => null);
        SetResourceReference(ForegroundProperty,"Ink");
        AutomationProperties.SetName(this,"Checking for updates");
        var layout = new Grid();
        layout.RowDefinitions.Add(new() { Height = new(1,GridUnitType.Star) });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Content = layout;
        var body = new StackPanel();
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        body.Children.Add(new TextBlock { Text = "Checking for updates", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new(0,0,0,18) });
        var line = new DockPanel();
        DockPanel.SetDock(count,Dock.Right);
        count.SetResourceReference(TextBlock.ForegroundProperty,"Gold");
        line.Children.Add(count);
        AutomationProperties.SetLiveSetting(Phase, AutomationLiveSetting.Polite);
        line.Children.Add(Phase);
        body.Children.Add(line);
        track.SetResourceReference(Panel.BackgroundProperty,"Line");
        fill.SetResourceReference(BackgroundProperty,"Gold");
        track.Children.Add(fill);
        var light = new LinearGradientBrush { StartPoint = new(0,.5), EndPoint = new(1,.5) };
        light.GradientStops.Add(new(Colors.Transparent,0));
        light.GradientStops.Add(new(Color.FromRgb(255,230,171),.62));
        light.GradientStops.Add(new(Colors.Transparent,1));
        beam = new() { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, Background = light, Width = 110, RenderTransform = sweep };
        track.Children.Add(beam);
        body.Children.Add(track);
        activity.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        activity.MinHeight = 20;
        body.Children.Add(activity);
        AutomationProperties.SetLiveSetting(preview, AutomationLiveSetting.Polite);
        body.Children.Add(preview);
        var footer = new DockPanel { Margin = new(0,16,0,0) };
        Grid.SetRow(footer,1);
        DockPanel.SetDock(CancelButton,Dock.Right);
        footer.Children.Add(CancelButton);
        elapsed.SetResourceReference(TextBlock.ForegroundProperty,"Muted");
        footer.Children.Add(elapsed);
        layout.Children.Add(footer);
        AutomationProperties.SetName(CancelButton,"Cancel refresh");
        CancelButton.Click += (_,_) => cancel();
        timer.Tick += (_,_) => Tick();
        timer.Start();
    }

    private void Tick()
    {
        var time = watch.Elapsed;
        ShowPreviewIfReady(time);
        elapsed.Text = $"{(int)time.TotalMinutes}:{time.Seconds:00} elapsed";
        var progress = read();
        if (progress is { Total: > 0 })
        {
            count.Text = $"{progress.Completed} of {progress.Total}";
            fill.Width = track.ActualWidth * Math.Clamp((double)progress.Completed / progress.Total, 0, 1);
            activity.Text = progress.ReadingStoreList ? "Waiting for the Store’s update list…"
                : progress.CurrentApp is { Length: > 0 } app ? "Checking " + app : "";
        }
        else
        {
            count.Text = activity.Text = "";
            fill.Width = 0;
        }
    }

    // Use the existing timer. Brief Store waits should not resize the dialog.
    internal void ShowPreviewIfReady(TimeSpan elapsedTime)
    {
        if (preview.Visibility == Visibility.Visible || pending is not { Count: > 0 } items || elapsedTime < showAfter) return;
        const int limit = 3;
        var heading = new DockPanel { Margin = new(0,0,0,4) };
        if (items.Count > limit)
        {
            var more = new TextBlock { Text = $"+{items.Count - limit} more", FontSize = 13 };
            more.SetResourceReference(ForegroundProperty, "Muted");
            DockPanel.SetDock(more, Dock.Right);
            heading.Children.Add(more);
        }
        var caption = new TextBlock { Text = "Desktop updates so far", FontSize = 13, FontWeight = FontWeights.SemiBold };
        caption.SetResourceReference(ForegroundProperty, "Gold");
        heading.Children.Add(caption);
        preview.Children.Add(heading);
        foreach (var item in items.Take(limit))
        {
            var row = new DockPanel { Margin = new(0,4,0,4) };
            var version = new TextBlock { Text = "→  " + item.Version, FontSize = 14, FontWeight = FontWeights.SemiBold,
                MaxWidth = 152, Margin = new(12,0,0,0), TextTrimming = TextTrimming.CharacterEllipsis };
            version.SetResourceReference(ForegroundProperty, "Good");
            DockPanel.SetDock(version, Dock.Right);
            row.Children.Add(version);
            row.Children.Add(new TextBlock { Text = item.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            preview.Children.Add(row);
        }
        preview.Visibility = Visibility.Visible;
        AutomationProperties.SetName(preview, caption.Text + ". " + string.Join(", ", items.Take(limit).Select(i => i.Name + " " + i.Version)));
        UIElementAutomationPeer.CreatePeerForElement(preview)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void SetPreview(IReadOnlyList<DesktopPreviewItem>? items)
    {
        if (ReferenceEquals(items, pending)) return;
        pending = items;
        showAfter = watch.Elapsed + TimeSpan.FromSeconds(1.5);
        preview.Visibility = Visibility.Collapsed;
        preview.Children.Clear();
        AutomationProperties.SetName(preview, "");
    }

    internal void Update(string phase, bool canCancel, bool motion, IReadOnlyList<DesktopPreviewItem>? desktop = null)
    {
        SetPreview(desktop);
        var label = phase switch
        {
            "Reading installed applications..." => "Finding installed apps…",
            "Refreshing public catalog metadata..." => "Checking update sources…",
            "Checking Microsoft Store updates..." => "Checking Microsoft Store updates…",
            "Comparing installed and available versions..." => "Comparing app versions…",
            "Checking desktop apps with Microsoft Store..." => "Checking desktop apps in Store…",
            "Updating the application list..." => "Updating your list…",
            _ => phase
        };
        if (Phase.Text != label)
        {
            Phase.Text = label;
            AutomationProperties.SetName(Phase,phase);
            UIElementAutomationPeer.CreatePeerForElement(Phase)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        CancelButton.IsEnabled = canCancel;
        Tick();
        if (MotionRunning == motion) return;
        MotionRunning = motion;
        beam.Visibility = motion ? Visibility.Visible : Visibility.Collapsed;
        var animation = new DoubleAnimation(-110,430,TimeSpan.FromSeconds(1.6)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(animation, 30);
        sweep.BeginAnimation(TranslateTransform.XProperty, motion ? animation : null);
    }

    internal void Stop()
    {
        SetPreview(null);
        timer.Stop();
        watch.Stop();
        MotionRunning = false;
        beam.Visibility = Visibility.Collapsed;
        sweep.BeginAnimation(TranslateTransform.XProperty,null);
    }
}
