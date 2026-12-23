using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Upracadabra.App;

// The tracks stay fixed to the painted sky. Each frame moves a band of
// light along each track and repositions the small cached glows.
internal sealed class HeaderLights : Canvas
{
    private readonly double left, scaleX, scaleY, start, end;
    private readonly IReadOnlyList<UIElement> stars;
    private readonly Illumination goldTrack, blueTrack;
    private readonly Light warm = new(Warm);
    private readonly Light cool = new(Cool);
    private readonly Light burst = new(Sparks);
    private readonly DispatcherTimer rest = new(DispatcherPriority.Background)
        { Interval = TimeSpan.FromSeconds(Cycle - Travel) };
    private TimeSpan? started;
    private int lastFrame = -1;
    internal const double Cycle = 8.2;
    private const double Travel = 7.8;
    private const double MeetingTime = 3.55;
    private const double Crossing = .566;
    private const int LowerStrand = 21;
    internal const int FrameLimit = 60;
    internal bool Playing { get; private set; }

    private static readonly Color Gold = Color.FromRgb(255,193,91);
    private static readonly Color Ice = Color.FromRgb(90,222,255);
    private static readonly Brush Pearl = Halo(Color.FromRgb(255,245,207));
    private static readonly BitmapSource Warm = Glow(Gold);
    private static readonly BitmapSource Cool = Glow(Ice);
    private static readonly BitmapSource Sparks = Burst();

    public HeaderLights(double width, double height, double inset, double logoWidth, IReadOnlyList<UIElement>? stars = null)
    {
        this.stars = stars ?? [];
        Width = width;
        Height = height;
        var span = Math.Min(width, 2180);
        left = (width - span) / 2;
        scaleX = span / 1024;
        scaleY = height / 154;
        start = inset + logoWidth + 14;
        end = width - inset - 100;
        Clip = new RectangleGeometry(new Rect(start, 0, Math.Max(0, end - start), height));
        IsHitTestVisible = false;
        UseLayoutRounding = false;
        SnapsToDevicePixels = false;
        var projection = Frozen(new MatrixTransform(scaleX, 0, 0, scaleY, left, 0));
        goldTrack = new Illumination(this, projection, 0, Gold, 1);
        blueTrack = new Illumination(this, projection, LowerStrand, Ice, -1);
        if (end <= start) return;

        Children.Add(goldTrack);
        Children.Add(blueTrack);

        Children.Add(warm);
        Children.Add(cool);
        Children.Add(burst);
        rest.Tick += StartPass;
        Unloaded += (_, _) => Clear();
    }

    internal void Play()
    {
        if (Playing || Children.Count == 0) return;
        Playing = true;
        StartPass(this, EventArgs.Empty);
    }

    private void StartPass(object? sender, EventArgs e)
    {
        rest.Stop();
        if (!Playing) return;
        // One small glint uses WPF's native timeline. This keeps rendering
        // synchronized with the display even on frames where the larger
        // lights don't move. Release it before the quiet interval.
        if (stars.Count > 0)
        {
            var pulse = new DoubleAnimation(.45, .82, TimeSpan.FromSeconds(Travel / 4))
            {
                AutoReverse = true, RepeatBehavior = new RepeatBehavior(2),
                FillBehavior = FillBehavior.Stop, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            stars[0].BeginAnimation(OpacityProperty, pulse);
        }
        started = null;
        lastFrame = -1;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        if (!Playing || rest.IsEnabled) return;
        var now = ((RenderingEventArgs)e).RenderingTime;
        started ??= now;
        var elapsed = (now - started.Value).TotalSeconds;
        if (elapsed >= Travel)
        {
            CompositionTarget.Rendering -= OnFrame;
            if (stars.Count > 0) stars[0].BeginAnimation(OpacityProperty, null);
            SetTime(Travel);
            rest.Start();
            return;
        }
        // Skip duplicate callbacks and never queue a backlog of missed frames.
        int frame = (int)(elapsed * FrameLimit + .5);
        if (frame <= lastFrame) return;
        lastFrame = frame;
        SetTime(elapsed);
    }

    internal void Clear()
    {
        if (!Playing) return;
        Playing = false;
        CompositionTarget.Rendering -= OnFrame;
        rest.Stop();
        if (stars.Count > 0) stars[0].BeginAnimation(OpacityProperty, null);
        SetTime(Travel);
    }

    private static T Frozen<T>(T item) where T : Freezable
    {
        item.Freeze();
        return item;
    }

    private static Brush Halo(Color tint)
    {
        var clear = Color.FromArgb(0, tint.R, tint.G, tint.B);
        var brush = new RadialGradientBrush(tint, clear);
        brush.GradientStops.Add(new(Color.FromArgb(86, tint.R, tint.G, tint.B), .36));
        return Frozen(brush);
    }

    // The same pair of cubic Béziers defines the painted strands and the
    // moving lights. The second control handle mirrors the first at the join.
    private static (Point A, Point B, Point C, Point D) Segment(int strand, bool second)
    {
        var t = strand / (double)LowerStrand;
        // The endpoint offset keeps both tracks together at Crossing.
        var join = new Point(598, 56 + 41.09 * t);
        var handle = new Point(521, -45 + 156 * t);
        return second
            ? (join, join + (join - handle), new(727, 114 - 110 * t), new(846, -25 + 63 * t))
            : (new(335, 109 - 45 * t), new(440, 132 - 73 * t), handle, join);
    }

    internal static Geometry Strand(int strand, Transform? projection = null)
    {
        var first = Segment(strand, false);
        var second = Segment(strand, true);
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(first.A, false, false);
            g.BezierTo(first.B, first.C, first.D, true, true);
            g.BezierTo(second.B, second.C, second.D, true, true);
        }
        if (projection is not null) path.Transform = projection;
        return Frozen(path);
    }

    internal Point Position(double t, int strand)
    {
        var (a, b, c, d) = Segment(strand, t > .5);
        var u = t > .5 ? 2 * t - 1 : 2 * t;
        var v = 1 - u;
        double Cubic(double p, double q, double r, double s) =>
            v*v*v*p + 3*v*v*u*q + 3*v*u*u*r + u*u*u*s;
        return new(left + scaleX * Cubic(a.X,b.X,c.X,d.X), scaleY * Cubic(a.Y,b.Y,c.Y,d.Y));
    }

    private static double Fade(double value)
    {
        var t = Math.Clamp(value, 0, 1);
        return t*t*(3 - 2*t);
    }

    private static BitmapSource Rasterize(int width, int height, Action<DrawingContext> paint)
    {
        var art = new DrawingVisual();
        using (var dc = art.RenderOpen()) paint(dc);
        var bitmap = new RenderTargetBitmap(width * 2, height * 2, 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(art);
        return Frozen(bitmap);
    }

    // Both Beziers run monotonically in X. A moving gradient on the frozen
    // curve follows every bend, including the part behind the moving glint.
    // The specks stay anchored to the sky and brighten only as it passes.
    private sealed class Illumination : Canvas
    {
        private readonly TranslateTransform offset = new();
        private readonly double origin;

        public Illumination(HeaderLights sky, Transform projection, int strand, Color tint, int direction)
        {
            Width = sky.Width;
            Height = sky.Height;
            Opacity = 0;
            var reach = Math.Clamp(sky.scaleX * 156, 104, 254);
            origin = direction > 0 ? reach : reach * .4;
            var band = new LinearGradientBrush
            {
                StartPoint = new(direction > 0 ? 0 : 1, 0),
                EndPoint = new(direction > 0 ? 1 : 0, 0)
            };
            void Stop(double at, double opacity, Color color) =>
                band.GradientStops.Add(new(Color.FromArgb((byte)(255 * opacity),
                    color.R, color.G, color.B), at));
            Stop(0, 0, tint);
            Stop(.18, .04, tint);
            Stop(.43, .34, tint);
            Stop(.62, .82, tint);
            Stop(1 / 1.4, 1, Color.FromRgb(255, 250, 231));
            Stop(.78, .44, tint);
            Stop(.89, .05, tint);
            Stop(1, 0, tint);

            var curve = Strand(strand, projection);
            var mask = new DrawingGroup();
            using (var dc = mask.Open())
            {
                Pen Line(byte alpha, double width) => new(new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255)), width);
                dc.DrawGeometry(null, Line(11, 12), curve);
                dc.DrawGeometry(null, Line(27, 4), curve);
                dc.DrawGeometry(null, Line(240, 1.35), curve);
                var random = new Random(3701 + strand);
                for (int i = 0; i < 52; i++)
                {
                    var p = sky.Position(.08 + .87 * random.NextDouble(), strand);
                    p.Y += (random.NextDouble() - .5) * (6 + 26 * random.NextDouble());
                    var radius = .37 + .78 * random.NextDouble();
                    dc.DrawEllipse(Brushes.White, null, p, radius, radius);
                }
            }
            var bounds = new Rect(0, 0, Width, Height);
            OpacityMask = Frozen(new DrawingBrush(mask)
            {
                ViewboxUnits = BrushMappingMode.Absolute, ViewportUnits = BrushMappingMode.Absolute,
                Viewbox = bounds, Viewport = bounds
            });
            Children.Add(new Border { Width = reach * 1.4, Height = Height, Background = Frozen(band), RenderTransform = offset });
        }

        public void Illuminate(double x, double opacity)
        {
            offset.X = x - origin;
            Opacity = opacity;
        }
    }

    private static BitmapSource Glow(Color tint) => Rasterize(88, 52, dc =>
    {
        var center = new Point(44, 26);
        var glow = Halo(tint);
        dc.PushOpacity(.48);
        dc.DrawEllipse(glow, null, center, 43, 25);
        dc.Pop();
        dc.DrawEllipse(glow, null, center, 17, 14);
        dc.DrawEllipse(Pearl, null, center, 7, 6);
        dc.DrawEllipse(Brushes.White, null, center, 1.65, 1.65);
    });

    private static BitmapSource Burst() => Rasterize(144, 80, dc =>
    {
        var warm = Halo(Gold);
        var cool = Halo(Ice);
        dc.PushOpacity(.65);
        dc.DrawEllipse(Pearl, null, new(72,40), 51, 24);
        dc.Pop();
        var random = new Random(1417);
        for (int i = 0; i < 23; i++)
        {
            var angle = random.NextDouble() * Math.Tau;
            var distance = 11 + 54 * random.NextDouble();
            var p = new Point(72 + Math.Cos(angle) * distance, 40 + Math.Sin(angle) * distance * .49);
            var radius = .5 + random.NextDouble() * .75;
            dc.PushOpacity(.45 + random.NextDouble() * .55);
            dc.DrawEllipse(i % 3 == 0 ? cool : warm, null, p, radius * 4, radius * 4);
            dc.DrawEllipse(Brushes.White, null, p, radius, radius);
            dc.Pop();
        }
    });

    private sealed class Light : Image
    {
        private readonly MatrixTransform motion = new();

        public Light(BitmapSource source)
        {
            Source = source;
            Opacity = 0;
            RenderTransform = motion;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        }

        public void Place(Point center, double scale, double alpha)
        {
            Opacity = alpha;
            if (alpha == 0) return;
            motion.Matrix = new Matrix(scale, 0, 0, scale,
                center.X - Source.Width * scale / 2, center.Y - Source.Height * scale / 2);
        }
    }

    internal void SetTime(double t)
    {
        if (t >= Travel)
        {
            goldTrack.Opacity = blueTrack.Opacity = 0;
            warm.Opacity = cool.Opacity = burst.Opacity = 0;
            foreach (var star in stars) star.Opacity = .45;
            return;
        }

        double age = t - MeetingTime;
        Move(warm, goldTrack, 0, Crossing + age * .151, t);
        Move(cool, blueTrack, LowerStrand, Crossing - age * .118, t);
        if (age is > 0 and < 1.4)
        {
            var scale = .18 + 1.1 * (1 - Math.Exp(-age * 2.5));
            burst.Place(Position(Crossing, 0), scale, Fade(age / .22) * (1 - Fade(age / 1.4)));
        }
        else burst.Opacity = 0;

        double phase = t / Travel * Math.PI;
        for (int i = 1; i < stars.Count; i++)
            stars[i].Opacity = .45 + .31 * Math.Sin(phase) * Math.Sin(4 * phase - i);
    }

    private void Move(Light sprite, Illumination track, int strand, double t, double seconds)
    {
        if (t is <= 0 or >= 1) { sprite.Opacity = track.Opacity = 0; return; }
        var p = Position(t, strand);
        var alpha = Fade((p.X - start) / 52) * Fade((end - p.X) / 56) *
            Fade(p.Y / 16) * Fade(t / .13) * Fade(seconds / .36) * Fade((Travel - seconds) / .45);
        track.Illuminate(p.X, alpha);
        sprite.Place(p, 1, alpha);
    }
}
