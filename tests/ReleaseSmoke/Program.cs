using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using Upracadabra.App;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;

sealed class ReleaseSmoke : IInventoryReader, ICatalogResolver
{
    public Task<InventorySnapshot> ReadAsync(CancellationToken token) => throw new InvalidOperationException("No live scan");
    public Task<CatalogResult> ResolveAsync(InstalledApp app, CancellationToken token) => throw new InvalidOperationException("No live catalog");

    [STAThread]
    static void Main(string[] args)
    {
        var assembly = typeof(MainWindow).Assembly;
        foreach (var name in new[] { "Upracadabra.dll", "Upracadabra.Core.dll", "Upracadabra.Platform.Windows.dll" })
        {
            var expected = SHA256.HashData(File.ReadAllBytes(Path.Combine(args.Single(), name)));
            var actual = SHA256.HashData(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, name)));
            if (!actual.SequenceEqual(expected)) throw new InvalidDataException("Stale reference");
        }
        if (assembly.GetTypes().Any(t => t.Namespace == "Upracadabra.App" &&
            new[] { "Fixture", "Diagnostic", "InspectionCommand", "InstalledUpdateAcceptance", "NativeFrameCapture" }.Any(t.Name.Contains)))
            throw new InvalidOperationException("Diagnostic code present");
        var rows = IndependentProviderUiFixtures.CreateRowsAsync().GetAwaiter().GetResult().Take(4).ToArray();
        var stub = new ReleaseSmoke();
        var vm = new MainWindowViewModel(new RefreshCoordinator(stub, stub));
        vm.SetSnapshot(new AppSnapshot(rows, [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, true));
        vm.UpdatesOnly = false;
        var application = new App();
        application.InitializeComponent();
        var ctor = typeof(MainWindow).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single(c => c.GetParameters().Any(p => p.Name == "presentationOnly"));
        var window = (MainWindow)ctor.Invoke([vm, null, true, null]);
        var surface = (Grid)window.Content;
        var grid = (DataGrid)window.FindName("ApplicationsGrid");
        foreach (var size in new[] { new Size(600,480), new Size(780,540), new Size(1040,624), new Size(2048,1080) })
        {
            surface.Measure(size);
            surface.Arrange(new Rect(size));
            surface.UpdateLayout();
            if (grid.Items.Count != rows.Length || rows.Length == 0 || grid.ActualWidth < 300 || grid.ActualHeight < 40)
                throw new InvalidOperationException($"Invalid content at {size}.");
        }
        Console.WriteLine($"PASS {assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion} with synthetic rows at four window sizes.");
    }
}
