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
public partial class App
{
    [STAThread] public static void Main(string[] args)
    {
        if (args is ["--signature-preview", var directory])
        {
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            app.ReducedMotionPreview = true;
            app.ApplyAccessibilityColors();
            app.Startup += async (_, _) =>
            {
                Directory.CreateDirectory(directory);
                try
                {
                    await global::Upracadabra.App.MainWindow.VerifySignatureAsync(directory);
                    File.WriteAllText(Path.Combine(directory, "validation.txt"), "Passed");
                    app.Shutdown(0);
                }
                catch (Exception error)
                {
                    File.WriteAllText(Path.Combine(directory, "validation.txt"), error.ToString());
                    app.Shutdown(1);
                }
            };
            Environment.ExitCode = app.Run();
            return;
        }
        Environment.ExitCode=InspectionCommandDispatcher.Run(args,
            directory=>RunInspection(()=>FirefoxVendorAdmissionDiagnostic.RunAsync(directory).GetAwaiter().GetResult()),
            (projection,directory)=>RunInspection(()=>FirefoxVendorAdmissionDiagnostic.LegacyFingerprintAsync(projection,directory).GetAwaiter().GetResult()),
            ()=>{RunStartup(args);return Environment.ExitCode;});
    }
    private static void RunInspection(Action inspect)
    {
        if(global::Upracadabra.Platform.Windows.AppUpdates.Elevation.WindowsProcessIdentity.IsElevated())
            {MessageBox.Show("Open Upracadabra normally. Windows approval is requested only for confirmed updates.","Upracadabra!");return;}
        inspect();
    }
    private static (App? app, bool smoke) CreateHarness(string[] args)
    {
        if(args.Length>0&&args[0]=="--owner-readonly-test"){Environment.ExitCode=args.Length==2?OwnerReadOnlyDiagnostic.Run(args[1]):42;return (null,false);}
        if(args.Length==2&&args[0]=="--native-catalog-lifetime-test"){Environment.ExitCode=NativeCatalogLifetimeDiagnostic.Run(args[1]);return (null,false);}
        if(args.Length==2&&args[0]=="--batch-elevation-test"){Environment.ExitCode=BatchElevationDiagnostic.RunAsync(args[1]).GetAwaiter().GetResult();return (null,false);}
        if(args.Length==5&&args[0]=="--inspect-msi-successor")
        {
            var current=MsiUpgradeIdentityReader.Read(args[2],args[3]);var report=new{Current=current,OldRegistrationPresentOrUnknown=MsiUpgradeIdentityReader.RegistrationPresentOrUnknown(args[1],args[3]),RelatedInstalledCount=current is null?-1:MsiUpgradeIdentityReader.RelatedInstalledCount(current.UpgradeCode),RealInstallerCalls=0,OwnerJournalChanged=false};
            var output=Path.GetFullPath(args[4]);Directory.CreateDirectory(output);File.WriteAllText(Path.Combine(output,"msi-successor.json"),System.Text.Json.JsonSerializer.Serialize(report,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));return (null,false);
        }
        if(args.Length==4&&args[0]=="--recover-cancel-copy"&&Guid.TryParse(args[1],out var copyId)){CancellationRecoveryDiagnostic.Run(Path.GetFullPath(args[3]),copyId,args[2],copyOnly:true);return (null,false);}
        if(args.Length==2&&args[0]=="--terminal-retry-test"){TerminalRetryDiagnostic.Run(Path.GetFullPath(args[1]));return (null,false);}
        if(args.Length==2&&args[0]=="--recover-cancel-copy"){CancellationRecoveryDiagnostic.Run(Path.GetFullPath(args[1]),copyOnly:true);return (null,false);}
        if(args.Length==2&&args[0]=="--inspect-cancel-recovery"){CancellationRecoveryDiagnostic.Run(Path.GetFullPath(args[1]));return (null,false);}
        if(args.Length==4&&args[0]=="--recover-cancel-attempt"&&Guid.TryParse(args[1],out var recoverId)){CancellationRecoveryDiagnostic.Run(Path.GetFullPath(args[3]),recoverId,args[2]);return (null,false);}
        if(args.Length==2&&args[0]=="--prepare-durable-test"){NativeDurablePreparationDiagnostic.RunAsync(Path.GetFullPath(args[1])).GetAwaiter().GetResult();return (null,false);}
        if(args.Any(x=>x.StartsWith("--acceptance-update",StringComparison.Ordinal))){MessageBox.Show("Legacy Velopack acceptance commands are retired. Use the new installer handoff acceptance.","Upracadabra!");return (null,false);}
        if(args.Length==2 && args[0]=="--lifetime-update-test"){global::Upracadabra.App.MainWindow.RunDetachedLifetimeDiagnostic(Path.GetFullPath(args[1]));return (null,false);}
        if(args.Length==2 && args[0]=="--prepare-update-test") {ReadOnlyPreparationDiagnostic.RunAsync(Path.GetFullPath(args[1])).GetAwaiter().GetResult();return (null,false);}
        if(args.Length==3 && args[0]=="--prepare-package-test") {PackagePreparationDiagnostic.Run(Path.GetFullPath(args[1]),Path.GetFullPath(args[2]));return (null,false);}
        var ownerRegression=args.Length is 2 or 3&&args[0]=="--owner-regression-test";
        var ownerAcceptance=args.Length is 2 or 3&&args[0]=="--owner-acceptance-test";
        var independentProfile = args.Length == 3 && args[0] == "--provider-ui-test" && args[2] == "independent";
        var ownerProfile=args.Length is 2 or 3&&args[0] is "--owner-correction-test" or "--owner-surface-test"&&(args.Length==2||args[2] is "normal" or "minimum" or "reduced" or "high-contrast");
        var dialogPreview=args.Length==2&&args[0]=="--dialog-design-preview";
        var smoke = ownerRegression || ownerAcceptance || dialogPreview || ownerProfile || independentProfile || args.Length == 2 && args[0] is "--smoke-test" or "--motion-test" or "--own-handoff-test" or "--refinement-test" or "--provider-ui-test";
        NativeWindowIdentity.SetProcess(smoke);
        var app = new App(); app.InitializeComponent();
        app.ProviderUiProbe=(args.Length==2||independentProfile)&&args[0]=="--provider-ui-test";
        app.ProviderUiProfile=independentProfile?"independent":"native";
        app.MotionProbe=args.Length==2&&args[0]=="--motion-test";
        app.DialogDesignPreview=dialogPreview;app.OwnerAcceptanceProbe=ownerAcceptance;app.OwnerRegressionProbe=ownerRegression;

        app.OwnerSurfaceProbe=ownerProfile&&args[0]=="--owner-surface-test";
        app.RefinementProbe=ownerProfile||args.Length==2&&args[0]=="--refinement-test";
        app.OwnerUiProfile=(ownerProfile||ownerAcceptance||ownerRegression)&&args.Length==3?args[2]:"normal";app.ReducedMotionPreview=app.OwnerUiProfile=="reduced";app.HighContrastPreview=app.OwnerUiProfile=="high-contrast";
        app.OwnHandoffProbe=args.Length==2&&args[0]=="--own-handoff-test";
        return (app, smoke);
    }
    internal bool HighContrastPreview { get; set; }
    internal bool ReducedMotionPreview {get;set;}
    internal bool ProviderUiProbe {get;set;}
    internal string ProviderUiProfile {get;set;} = "native";
    internal bool DialogDesignPreview {get;set;}
    internal bool OwnerAcceptanceProbe {get;set;}
    internal bool OwnerRegressionProbe {get;set;}
    internal bool OwnerSurfaceProbe {get;set;}
    internal bool MotionProbe {get;set;}
    internal bool OwnHandoffProbe {get;set;}
    internal bool RefinementProbe {get;set;}
    internal string OwnerUiProfile {get;set;}="normal";
    internal bool IsHighContrast => SystemParameters.HighContrast || HighContrastPreview;
}
