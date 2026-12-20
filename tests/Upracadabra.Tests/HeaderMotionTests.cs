using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Upracadabra.App;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public class HeaderMotionTests
{
    [Theory]
    [InlineData(600, 88, 12, 194)]
    [InlineData(1152, 100, 24, 230)]
    [InlineData(2560, 116, 364, 270)]
    public void LightsTravelInsideArtworkAndClearOnPause(int width, int height, int inset, int logo) => Sta(() =>
    {
        var sky = new HeaderLights(width, height, inset, logo);
        sky.Measure(new Size(width, height));
        sky.Arrange(new Rect(0, 0, width, height));
        Assert.False(sky.IsHitTestVisible);
        Assert.True((sky.Position(.566, 0) - sky.Position(.566, 21)).Length < 2);
        byte[] Pixels()
        {
            var visual = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            visual.Render(sky);
            var pixels = new byte[width * height * 4];
            visual.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }

        var still = Pixels();
        Assert.False(sky.Playing);
        sky.Play();
        sky.SetTime(2.75);
        Assert.True(sky.Playing);
        var layers = sky.Children.OfType<Image>().Select(item => item.Source).ToArray();
        Assert.Equal(3, layers.Length);
        Assert.All(layers, image => Assert.True(image.IsFrozen));
        // Hidden layers retain their last transform until the next visible sample.
        (Matrix? Transform, double Opacity)[] State() => sky.Children.OfType<Image>()
            .Select(item => (item.Opacity > 0 ? item.RenderTransform.Value : (Matrix?)null, item.Opacity)).ToArray();
        var firstPass = State();
        var flight = Pixels();
        Assert.False(still.AsSpan().SequenceEqual(flight));
        sky.SetTime(3.95);
        var crossingState = State();
        Assert.All(crossingState, layer => Assert.True(layer.Opacity > 0));
        var crossing = Pixels();
        Assert.False(flight.AsSpan().SequenceEqual(crossing));
        for (int row = 0; row < height; row++)
        {
            var line = crossing.AsSpan(row * width * 4, width * 4);
            Assert.False(line[..((inset + logo) * 4)].ContainsAnyExcept((byte)0));
            Assert.False(line[((width - inset - 100) * 4)..].ContainsAnyExcept((byte)0));
        }
        Assert.Equal(layers, sky.Children.OfType<Image>().Select(item => item.Source));
        sky.Clear();
        Assert.False(sky.Playing);
        Assert.True(still.AsSpan().SequenceEqual(Pixels()));
        sky.Play();
        sky.SetTime(2.75);
        Assert.Equal(firstPass, State());
        // WPF can round interpolated edge colors differently on a second draw.
        // Require exact motion state and at most one level of channel rounding.
        var replay = Pixels();
        Assert.Equal(flight.Length, replay.Length);
        for (int i = 0; i < flight.Length; i++)
            if (Math.Abs(flight[i] - replay[i]) > 1) Assert.Fail($"Changed color at byte {i}");
        sky.SetTime(3.95);
        Assert.Equal(crossingState, State());
        sky.SetTime(8);
        Assert.True(still.AsSpan().SequenceEqual(Pixels()));
        sky.Clear();
    });

    [Fact]
    public void GoldLightIlluminatesTheBendAndLeavesTheTangentDark() => Sta(() =>
    {
        const int width = 1152, height = 154;
        var sky = new HeaderLights(width, height, 24, 230);
        sky.Measure(new Size(width, height));
        sky.Arrange(new Rect(0, 0, width, height));
        byte[] Render(double seconds)
        {
            sky.SetTime(seconds);
            var frame = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            frame.Render(sky);
            var pixels = new byte[width * height * 4];
            frame.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }

        int Peak(byte[] pixels, Point p)
        {
            int peak = 0;
            for (int y = (int)p.Y - 1; y <= (int)p.Y + 1; y++)
                for (int x = (int)p.X - 1; x <= (int)p.X + 1; x++)
                    peak = Math.Max(peak, pixels[(y * width + x) * 4 + 3]);
            return peak;
        }

        // At the crest, the straight tangent of the old sprite left the curve.
        var head = sky.Position(.48, 0);
        var direction = head - sky.Position(.479, 0);
        var bend = sky.Position(.40, 0);
        var tangent = head + direction * ((bend.X - head.X) / direction.X);
        Assert.True((tangent - bend).Length > 8);
        var passing = Render(3.55 + (.48 - .566) / .151);
        Assert.True(Peak(passing, bend) > 60);
        Assert.True(Peak(passing, tangent) < 24);
        Assert.Equal(0, Peak(Render(.8), bend));
    });

    [Fact]
    public void UnloadingStopsTheGlintAndRestoresStillArtwork() => Sta(() =>
    {
        var stars = Enumerable.Range(0, 3).Select(_ => new Border { Opacity = .45 }).ToArray();
        var sky = new HeaderLights(1152, 154, 24, 230, stars);
        sky.Play();
        sky.Play();
        sky.SetTime(2.75);
        Assert.True(stars[0].HasAnimatedProperties);
        Assert.Contains(sky.Children.OfType<Image>(), item => item.Opacity > 0);
        sky.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Assert.False(sky.Playing);
        Assert.False(stars[0].HasAnimatedProperties);
        Assert.All(stars, dot => Assert.Equal(.45, dot.Opacity));
        Assert.All(sky.Children.Cast<UIElement>(), item => Assert.Equal(0, item.Opacity));
    });

    [Fact]
    public void ResizingReusesTheThreeSmallBitmaps() => Sta(() =>
    {
        var first = new HeaderLights(1152, 154, 24, 230);
        var second = new HeaderLights(2048, 192, 64, 270);
        foreach (var (a,b) in first.Children.OfType<Image>().Zip(second.Children.OfType<Image>()))
        {
            Assert.Same(a.Source, b.Source);
            var bitmap = Assert.IsAssignableFrom<BitmapSource>(a.Source);
            Assert.InRange(bitmap.PixelWidth, 1, 288);
            Assert.InRange(bitmap.PixelHeight, 1, 160);
        }
        var tiny = new HeaderLights(320, 120, 20, 220);
        tiny.Play();
        Assert.False(tiny.Playing);
    });

    [Fact]
    public void TurningOffScanMotionLeavesProgressAndCurrentAppLive() => Sta(() =>
    {
        var tally = new ScanTally(1, 7, "Git");
        var scan = new RefreshContent(() => { }, () => tally);
        try
        {
            const string phase = "Comparing installed and available versions...";
            scan.Update(phase, true, true);
            Assert.True(scan.MotionRunning);
            tally = new(3, 7, "Example");
            scan.Update(phase, true, false);
            Assert.False(scan.MotionRunning);
            Assert.True(scan.CancelButton.IsEnabled);
            scan.Measure(new Size(474, 300));
            scan.Arrange(new Rect(0, 0, 474, 300));
            var blocks = Descendants(scan).OfType<TextBlock>().Select(b => b.Text).ToList();
            Assert.Contains("Checking Example", blocks);
            Assert.Contains("3 of 7", blocks);
            tally = new ScanTally(3, 7) { ReadingStoreList = true };
            scan.Update("Checking Microsoft Store updates...", true, false);
            var waiting = Descendants(scan).OfType<TextBlock>().Select(b => b.Text).ToArray();
            Assert.Contains("Waiting for the Store’s update list…", waiting);
            Assert.DoesNotContain("Checking Example", waiting);
            Assert.Contains("3 of 7", waiting);
            var beam = Assert.Single(Descendants(scan).OfType<Border>(),
                b => b.RenderTransform is TranslateTransform && b.Background is LinearGradientBrush);
            Assert.Equal(Visibility.Collapsed, beam.Visibility);
            scan.Update(phase, true, true);
            Assert.Equal(Visibility.Visible, beam.Visibility);
        }
        finally { scan.Stop(); }
        Assert.False(scan.MotionRunning);
    });

    [Fact]
    public void SlowStoreWaitShowsAtMostThreeReadOnlyOffersAndClearsOnCancellation() => Sta(() =>
    {
        var scan = new RefreshContent(() => { });
        try
        {
            var items = Enumerable.Range(1, 5).Select(i => new DesktopPreviewItem($"Tool {i}", "2.0")).ToArray();
            const string phase = "Checking Microsoft Store updates...";
            scan.Update(phase, true, false, items);
            scan.ShowPreviewIfReady(TimeSpan.Zero);
            scan.Measure(new Size(390, 260));
            scan.Arrange(new Rect(0, 0, 390, 260));
            string[] Text() => Descendants(scan).OfType<TextBlock>().Select(b => b.Text).ToArray();
            Assert.DoesNotContain("Tool 1", Text());
            scan.ShowPreviewIfReady(TimeSpan.FromSeconds(3));
            scan.Update(phase, true, false, items);
            scan.Measure(new Size(390, 260));
            scan.Arrange(new Rect(0, 0, 390, 260));
            Assert.Contains("Desktop updates so far", Text());
            Assert.Contains("+2 more", Text());
            Assert.Contains("Tool 3", Text());
            Assert.DoesNotContain("Tool 4", Text());
            Assert.Equal(3, Text().Count(t => t == "→  2.0"));
            Assert.Same(scan.CancelButton, Assert.Single(Descendants(scan).OfType<Button>()));
            scan.Update("Cancelling refresh...", false, false);
            scan.ShowPreviewIfReady(TimeSpan.FromSeconds(10));
            Assert.DoesNotContain("Tool 1", Text());
        }
        finally { scan.Stop(); }
    });

    private static IEnumerable<DependencyObject> Descendants(DependencyObject item)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(item); i++)
        {
            var child = VisualTreeHelper.GetChild(item, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static void Sta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { test(); } catch (Exception e) { failure = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
