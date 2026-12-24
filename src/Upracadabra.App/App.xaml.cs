using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Platform.Windows;
using Upracadabra.Core.Refresh;
using Upracadabra.App.Updates;
using Upracadabra.Core.Updates;
using Upracadabra.Core.Providers;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Platform.Windows.AppUpdates;

namespace Upracadabra.App;
public partial class App : Application
{

    public const string PackageId = "JRF.Upracadabra";
    public const string Channel = "win-x64-stable";
    internal static bool IsPreview => System.Reflection.CustomAttributeExtensions
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(App).Assembly)
        ?.InformationalVersion.Split('+')[0].EndsWith("-preview", StringComparison.Ordinal) == true;
    private Mutex? instance;
    public bool HasExclusiveInstance { get; private set; }
    public bool HasThirdPartyUpdateInProgress { get; internal set; }
#if !UI_DIAGNOSTICS
    [STAThread] public static void Main(string[] args) => RunStartup(args);
#endif
    private static void RunStartup(string[] args)
    {
#if STORE_PACKAGE
        if(args.Length>0&&args[0]=="--native-dependency-worker")
#else
        if(args.Length>0&&args[0] is "--native-elevated-batch" or "--native-dependency-worker")
#endif
        {Environment.ExitCode=global::Upracadabra.Platform.Windows.AppUpdates.Elevation.WindowsElevatedBatchHost.RunAsync(args).GetAwaiter().GetResult();return;}
        if(global::Upracadabra.Platform.Windows.AppUpdates.Elevation.WindowsProcessIdentity.IsElevated())
#if STORE_PACKAGE
        {MessageBox.Show("Open Upracadabra normally.","Upracadabra!");return;}
#else
        {MessageBox.Show("Open Upracadabra normally. Windows approval is requested only for confirmed updates.","Upracadabra!");return;}
#endif

#if UI_DIAGNOSTICS
        var (app, smoke) = CreateHarness(args);
        if (app is null) return;
        var data = smoke ? Path.Combine(Path.GetFullPath(args[1]), "smoke-cache") : LocalDataDirectory();
#else
        // Unsupported arguments must never start a scan or any diagnostic/export action.
        if (args.Length != 0) { Environment.ExitCode = 2; return; }
        NativeWindowIdentity.SetProcess(false);
        var app = new App();
        app.InitializeComponent();
        var data = LocalDataDirectory();
#endif
        OwnInstanceLease lease;
        try { lease = new(data); } catch (IOException) { return; }
        using var instanceLease = lease;
        var mutexName = @"Local\JRF.Upracadabra.Instance";
#if UI_DIAGNOSTICS
        if (smoke) mutexName = @"Local\JRF.Upracadabra.NativeUiValidation";
#endif
        app.instance = new Mutex(false, mutexName);
        bool acquired;
        try { acquired = app.instance.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
        app.HasExclusiveInstance = acquired;
#if UI_DIAGNOSTICS
        if (smoke) app.HasExclusiveInstance = false;
#endif
        if (!acquired) { MessageBox.Show("Upracadabra is already open or finishing an update. Wait for the update to finish before reopening it.", "Upracadabra!"); return; }
        app.ApplyAccessibilityColors(); SystemParameters.StaticPropertyChanged += (_, _) => app.Dispatcher.Invoke(app.ApplyAccessibilityColors);
#if UI_DIAGNOSTICS
        InstalledUpdateAcceptance? acceptance = null;
        IAppUpdateBackend? backend = smoke ? null : CreateProductionUpdateBackend(enableRecovery:true);
        var window = new MainWindow(app.ProviderUiProbe ? global::Upracadabra.App.MainWindow.CreateProviderValidationViewModel() : smoke ? global::Upracadabra.App.MainWindow.CreateMockupValidationViewModel() : CreateProductionViewModel(data), smoke ? Path.GetFullPath(args[1]) : null, acceptance,smoke?(app.OwnHandoffProbe?global::Upracadabra.App.MainWindow.CreateHandoffFixtureController():global::Upracadabra.App.MainWindow.CreateRefinementController()):null,appUpdateBackend:backend);
        if (smoke) window.Title = "Upracadabra! - native UI validation";
        if(app.OwnerUiProfile=="minimum")window.SourceInitialized+=(_,_)=>{window.Width=window.MinWidth;window.Height=window.MinHeight;};
#else
        AppBadge.Logos = new(AppLogoCache.ReadAsync);
        var backend = CreateProductionUpdateBackend(enableRecovery:true);
        var window = new MainWindow(CreateProductionViewModel(data), appUpdateBackend:backend);
#endif
        app.Run(window); app.instance.ReleaseMutex(); app.instance.Dispose();
    }
    private static MainWindowViewModel CreateProductionViewModel(string data)
    {
        var catalog = new WinGetClient();
        var reader = CreateInventoryReader();
        var store = new Upracadabra.Platform.Windows.Store.StoreUpdateProvider(new Upracadabra.Platform.Windows.Store.WindowsStoreCliRunner(maxConcurrent: 3),
            new Upracadabra.Platform.Windows.Store.WindowsStoreIdentityReader(new Upracadabra.Platform.Windows.Store.WindowsStoreRegistrationSource()));
        var desktop = new Upracadabra.Platform.Windows.Store.DesktopStoreChecks(data);
        Func<ProviderBinding, bool>? localSetup = null;
#if !STORE_PACKAGE
        localSetup = PublisherInstallation.CanUse;
#endif
        var sources = DefaultMetadataProviders.CreateResolver(catalog, global::Upracadabra.Platform.Windows.OfficeReleaseChannel.ForProduct,
            new PythonSetupSource(catalog), global::Upracadabra.Platform.Windows.BuildToolsChannel.IsStable, localSetup);
        var coordinator = new RefreshCoordinator(reader, new Upracadabra.Core.Store.StoreSupplementingResolver(sources, store),
            refreshCatalog: catalog.RefreshAsync, desktopStore: desktop, preferences: new ScanPreferences(data),
            groupInventory: new WindowsInventoryGroups().Find);
        return new(coordinator, new SnapshotCache(data), dependency: productionDependency,
            desktopStore: desktop, attempts: new FileUpdateAttemptJournal(Path.Combine(data, "update-attempts")))
            { VerifyClient = InstalledAppLauncher.CanOpen };
    }
    internal static IInventoryReader CreateInventoryReader()
        => new FirefoxEnrichedInventory(new DesktopInventory(
            new InventoryReader([new WinGetInventorySource(), new RegistryInventorySource(), new CurrentUserPackageSource(), new MsiFamilyInventorySource()]),
            new WinGetInstalledCopyCatalog()));
    internal static WinGetDownloadCancellationRecovery CreateAttemptRecovery(FileUpdateAttemptJournal journal)
        =>new(journal,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Packages","Microsoft.DesktopAppInstaller_8wekyb3d8bbwe","LocalState","DiagOutputDir"),new NativeDownloadCancellationEnvironment());
    private static DependencyRegistrationRecovery? productionDependency;
    internal static IAppUpdateBackend CreateProductionUpdateBackend(Action<AppUpdatePreparationStep>? diagnostic=null,bool enableRecovery=false)
    {
        var journal=new FileUpdateAttemptJournal(Path.Combine(LocalDataDirectory(),"update-attempts"));
        var os=new WindowsDependencyRegistration();
        var dependency=new DependencyRegistrationRecovery(journal,NativeReadLifetime.Shared,os.ReadAsync,os.UserSid);
        if(enableRecovery)productionDependency=dependency;
        var flow=new DependencyUpdateFlow(NativeReadLifetime.Shared,()=>global::Upracadabra.Platform.Windows.AppUpdates.Elevation.OwnedWorkerLifetime.Shared.DrainAsync(TimeSpan.FromSeconds(30)),new WindowsDependencyWorker().RunAsync,os.ReadAsync,os.UserSid);
        var recovery=enableRecovery?new DependencyFirstRecovery(dependency,CreateAttemptRecovery(journal)):null;
        var python = new PythonSetupSource();
        return new AppUpdateBackendRouter([
            new(PythonSetupPolicy.Adapter, PythonSetupPolicy.Source, new PythonSetupBackend(python,
                new PythonSetupInstaller(Path.Combine(LocalDataDirectory(), "python-setup"), python), new UpdateAttemptCoordinator(journal))),
#if STORE_PACKAGE
            new("winget",ManifestResolver.PublicSourceId,new WinGetAppUpdateBackend(diagnostic:diagnostic,attempts:new UpdateAttemptCoordinator(journal,recovery),dependencyFlow:flow))]);
#else
            new(FirefoxVendorPolicy.Adapter,FirefoxVendorPolicy.Source,new FirefoxVendorBackend(new WindowsFirefoxVendorEnvironment(),new FirefoxVendorMetadata(),new UpdateAttemptCoordinator(journal),reviews=>new ElevationBatchSession(new ConfirmedUpdateBatch(reviews),new global::Upracadabra.Platform.Windows.AppUpdates.Elevation.WindowsElevationLauncher().LaunchAsync))),
            new("winget",ManifestResolver.PublicSourceId,new WinGetAppUpdateBackend(diagnostic:diagnostic,attempts:new UpdateAttemptCoordinator(journal,recovery),createElevationBatch:reviews=>new ElevationBatchSession(new ConfirmedUpdateBatch(reviews),new global::Upracadabra.Platform.Windows.AppUpdates.Elevation.WindowsElevationLauncher().LaunchAsync),dependencyFlow:flow))]);
#endif
    }
    private sealed class DependencyFirstRecovery(DependencyRegistrationRecovery dependency,WinGetDownloadCancellationRecovery native):IUpdateAttemptRecovery
    {
        public async Task<bool> TryRecoverAsync(UpdateJournalReadResult read,CancellationToken ct)
        {
            if(await dependency.TryRecoverAsync(read,ct))return true;
            return !NativeReadLifetime.Shared.Paused&&await native.TryRecoverAsync(read,ct);
        }
    }
    public static string LocalDataDirectory()
    {
#if STORE_PACKAGE
        // Packaged classic apps redirect new LocalAppData writes here. Use the
        // same physical directory as the previous package. The journal must
        // verify every handle without accepting arbitrary redirection.
        var cache = global::Windows.Storage.ApplicationData.Current.LocalCacheFolder.Path;
        if (!Path.IsPathFullyQualified(cache)) throw new IOException("Package storage unavailable.");
        return Path.Combine(cache, "Local", "Upracadabra", "data");
#else
        var id = new Guid("F1B32785-6FBA-4FCF-9D55-7B8E7F157091");
        Marshal.ThrowExceptionForHR(SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var pointer));
        try { return Path.Combine(Marshal.PtrToStringUni(pointer)!, "Upracadabra", "data"); } finally { Marshal.FreeCoTaskMem(pointer); }
#endif
    }
#if !STORE_PACKAGE
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
#endif
#if !UI_DIAGNOSTICS
    internal bool IsHighContrast => SystemParameters.HighContrast;
    internal bool ReducedMotionPreview => false;
#endif
    private bool darkMode;

    internal void SetAppearance(bool dark)
    {
        if (dark == darkMode) return;
        darkMode = dark;
        ApplyAccessibilityColors();
    }

    // Resolve both themes through the same dynamic brushes so open dialogs,
    // recycled cells and Windows contrast changes all update together.
    internal void ApplyAccessibilityColors()
    {
        Resources["HighContrast"] = IsHighContrast;
        void Paint(string key, string light, string dark, Color contrast)
        {
            var color = IsHighContrast ? contrast : (Color)ColorConverter.ConvertFromString(darkMode ? dark : light);
            Resources[key] = new SolidColorBrush(color);
        }

        var text = SystemColors.WindowTextColor;
        var background = SystemColors.WindowColor;
        var highlight = SystemColors.HighlightColor;
        var onHighlight = SystemColors.HighlightTextColor;
        Paint("Ink", "#102440", "#F3F7FF", text);
        Paint("Muted", "#506380", "#ADC0DB", text);
        Paint("Surface", "#F2F5FA", "#0B1321", background);
        Paint("Raised", "#FFFFFF", "#152135", background);
        Paint("Passive", "#FFFFFF", "#152135", background);
        Paint("SearchGlass", "#F6F8FC", "#19283F", background);
        Paint("Line", "#CBD7EB", "#3F516C", text);
        Paint("SubtleLine", "#DDE6F2", "#293951", text);
        Paint("Gold", "#2053D9", "#92B6FF", highlight);
        Paint("OnAccent", "#FFFFFF", "#091933", onHighlight);
        Paint("Good", "#00715F", "#61E4CC", text);
        Paint("Concern", "#954700", "#FFCF8A", text);
        Paint("HighlightRow", "#E8F0FF", "#1D3459", background);
        Paint("RowSelectionOutline", "#B3CAFA", "#7399DC", highlight);
        Paint("Header", "#112044", "#101E39", background);
        Paint("HeaderInk", "#F9FBFF", "#F9FBFF", text);
        Paint("HeaderMuted", "#D9E5FF", "#D9E5FF", text);
        Paint("HeaderHover", "#293B61", "#263C62", background);
        Paint("Honey", "#FFE09B", "#FFE09B", highlight);
        Paint("OnHoney", "#142042", "#142042", onHighlight);
        Paint("Thumb", "#778AA8", "#7388A8", text);
    }
}
