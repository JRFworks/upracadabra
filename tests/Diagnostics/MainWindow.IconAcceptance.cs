using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Upracadabra.App;

public partial class MainWindow
{
    private const string ApprovedIconHash = "5B468519B241877A015D6A561DDD8588D07CA04A54741EF4749A1FC5ECF027CA";
    private async Task RunIconAcceptanceAsync(string directory)
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/upracadabra.ico"))
            ?? throw new InvalidDataException("Approved ICO resource is missing.");
        byte[] icon;
        using (resource.Stream) using (var copy = new MemoryStream()) { resource.Stream.CopyTo(copy); icon = copy.ToArray(); }
        var actualHash = Convert.ToHexString(SHA256.HashData(icon));
        if (actualHash != ApprovedIconHash) throw new InvalidDataException("Embedded icon differs from owner-approved bytes.");
        using var source = new MemoryStream(icon);
        var frames = BitmapDecoder.Create(source, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames;
        var observations = new List<object>();
        void Inspect(Window window, string label)
        {
            if (window.Icon is null) throw new InvalidOperationException("Window icon is not bound: " + label);
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) throw new InvalidOperationException("Owned window has no native handle.");
            foreach (var (kind, suffix) in new[] { (1, "big"), (0, "small") })
            {
                var handle = GetOwnedWindowIcon(hwnd, 0x007F, (IntPtr)kind, IntPtr.Zero);
                if (handle == IntPtr.Zero) throw new InvalidOperationException("Owned window lacks native " + suffix + " icon.");
                var bitmap = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                var expected = frames.FirstOrDefault(f => f.PixelWidth == bitmap.PixelWidth && f.PixelHeight == bitmap.PixelHeight)
                    ?? throw new InvalidDataException("Native icon size is absent from the approved ICO.");
                var pixelFormat = PixelFormats.Pbgra32;
                var actual = new FormatConvertedBitmap(bitmap, pixelFormat, null, 0);
                var approved = new FormatConvertedBitmap(expected, pixelFormat, null, 0);
                var stride = bitmap.PixelWidth * 4;
                var a = new byte[stride * bitmap.PixelHeight]; var b = new byte[a.Length];
                actual.CopyPixels(a, stride, 0); approved.CopyPixels(b, stride, 0);
                var maxDifference = a.Zip(b, (x, y) => Math.Abs(x - y)).Max();
                if (maxDifference > 2) throw new InvalidDataException($"Native {label} {suffix} pixels differ from approved icon; max={maxDifference}.");
                using var output = File.Create(Path.Combine(directory, $"icon-{label}-{suffix}.png"));
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(output);
                observations.Add(new { Window = label, NativeIcon = suffix, bitmap.PixelWidth, bitmap.PixelHeight, MaxPremultipliedChannelDifference = maxDifference });
            }
        }
        Inspect(this, "main");
        var count=Application.Current.Windows.Count;var about=ShowAboutAsync();
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if(Application.Current.Windows.Count!=count)throw new InvalidOperationException("About created a native window.");
        Inspect(this,"about-parent");CompleteModal(false);await about;
        File.WriteAllText(Path.Combine(directory, "icon-runtime.json"), JsonSerializer.Serialize(new
        {
            Passed = true, EmbeddedIconSha256 = actualHash, ApprovedFrameCount = frames.Count, NativeWindows = observations,
            ShowInTaskbar, ActualInstalledProduct = acceptance is not null,
            Scope = "Owned native WPF main HICON with hosted About and taskbar source; physical shell/taskbar/pin cache inspection remains owner acceptance",
            NoInstallerOrGlobalShellChange = true
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr GetOwnedWindowIcon(IntPtr hwnd, uint message, IntPtr wparam, IntPtr lparam);
}
