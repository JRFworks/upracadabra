using System.IO;
using System.Net.Http;
using System.Text.Json;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows;
using Upracadabra.Platform.Windows.AppUpdates;
namespace Upracadabra.App;
// Deliberately separate composition: no IAppUpdateBackend, journal, recovery, helper or executor.
internal static class OwnerReadOnlyDiagnostic
{
    internal static int Run(string output)
    {
        string directory;
        try
        {
            directory=Path.GetFullPath(output);
            var temp=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
            if(!directory.StartsWith(temp,StringComparison.OrdinalIgnoreCase)||Directory.Exists(directory)||File.Exists(directory))return 42;
            for(var parent=Directory.GetParent(directory);parent is not null;parent=parent.Parent)
                if((parent.Attributes&FileAttributes.ReparsePoint)!=0)return 42;
        }
        catch{return 42;}
        using var mutex=new Mutex(false,@"Local\JRF.Upracadabra.Instance");
        bool acquired;try{acquired=mutex.WaitOne(0);}catch(AbandonedMutexException){acquired=true;}
        if(!acquired)return 44;
        try{return RunAsync(directory).GetAwaiter().GetResult();}finally{mutex.ReleaseMutex();}
    }
    private static async Task<int> RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var reports=new List<object>();var checks=new List<string>();
        void Check(bool value,string label)=>checks.Add((value?"PASS: ":"FAIL: ")+label);
        using var deadline=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct=deadline.Token;
        using var transport=new MetadataOnlyTransport();
        using var http=new HttpClient(transport){Timeout=TimeSpan.FromSeconds(30)};
        try
        {
            // This is exactly the production merged/enriched inventory factory and resolver.
            var inventory=await App.CreateInventoryReader().ReadAsync(ct);
            var resolver=DefaultMetadataProviders.CreateResolver(new WinGetClient());
            var scope=new (string Label,Func<InstalledApp,bool> Match)[]{
                ("Firefox",a=>FirefoxInstallationReader.IsCandidate(a)),
                ("DesktopRuntime8.0.6",a=>a.ProductCode?.Equals("{942f6911-1a02-4186-8c4c-b27eb2b9733d}",StringComparison.OrdinalIgnoreCase)==true),
                ("DesktopRuntime8.0.32",a=>a.ProductCode?.Equals("{ae6de048-c0e4-4d6a-937f-09acccf3a971}",StringComparison.OrdinalIgnoreCase)==true),
                ("AppInstaller",a=>a.PackageFamilyName?.Equals(UpdaterDependencyPolicy.Family,StringComparison.OrdinalIgnoreCase)==true),
                ("Claude",a=>a.PackageFamilyName?.Equals("Claude_pzs8sxrjxfjjc",StringComparison.OrdinalIgnoreCase)==true)};
            foreach(var sample in scope)
            {
                var matches=inventory.Apps.Where(sample.Match).ToArray();
                if(matches.Length!=1){Check(false,sample.Label+": exact merged row count "+matches.Length);continue;}
                var app=matches[0];var channel=app.Channel;var original=UpdatePlanningRequest.Fingerprint(app);
                try
                {
                    var catalog=await resolver.ResolveAsync(app,ct);var row=AppStatusEvaluator.Evaluate(app,catalog,DateTimeOffset.UtcNow);
                    Check(catalog.InstalledCopy is {State:InstalledCopyState.Exact or InstalledCopyState.DifferentCopy} copy&&catalog.Latest is {} known&&copy.Binds(app,known),sample.Label+": native installed-copy assessment is bound and conclusive");
                    if(sample.Label=="DesktopRuntime8.0.6")Check(catalog.InstalledCopy?.State==InstalledCopyState.DifferentCopy&&!AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow)&&RowPresentation.HasPageAction(row,DateTimeOffset.UtcNow),"Older runtime keeps metadata with wrong-copy official-page action");
                    object? vendor=null;object? dependency=null;var failures=new List<object>();
                    if(catalog.InstalledCopy?.State==InstalledCopyState.Failed)
                    {
                        // Same read-only catalog adapter, surfaced here only to locate its swallowed failure.
                        var type=typeof(WinGetClient).Assembly.GetType("Upracadabra.Platform.Windows.WinGetInstalledCopyCatalog",true)!;
                        var native=(IInstalledCopyCatalog)Activator.CreateInstance(type,true)!;
                        try{var local=await native.FindLocalAsync(app,ct);failures.Add(new{Stage="Local",Result=local});}
                        catch(Exception error){failures.Add(new{Stage="Local",Error=error.ToString(),error.HResult});}
                        if(catalog.Latest is {} release)
                        {
                            try{var scoped=await native.FindScopedAsync(app,release.SourceId,release.PackageId,app.Scope??"unknown",ct);failures.Add(new{Stage="Scoped",Result=scoped});}
                            catch(Exception error){failures.Add(new{Stage="Scoped",Error=error.ToString(),error.HResult});}
                        }
                    }
                    if(sample.Label=="Firefox")
                    {
                        if(app.FirefoxInstallation is null)
                        {
                            try{await new FirefoxInstallationReader().ReadAsync(app,ct);failures.Add(new{Stage="FirefoxAdmission",Result="Retry admitted; original enrichment still lacked proof."});}
                            catch(Exception error){failures.Add(new{Stage="FirefoxAdmission",Error=error.ToString(),error.HResult,RegistrationWitnesses=app.IdentityEvidence.Select(x=>new{x.Kind,x.Key,x.Scope,x.Version,x.Publisher,x.View})});}
                        }
                        Check(app.FirefoxInstallation?.Binds(app)==true,"Firefox physical admission binds actual merged inventory");
                        Check(app.IdentityEvidence.Any(x=>x.Kind=="registry")&&app.IdentityEvidence.Any(x=>x.Kind=="winget-arp"),"Firefox merged registry and native witnesses retained");
                        Check(app.Channel==channel&&UpdatePlanningRequest.Fingerprint(app)==original,"Firefox original native channel and inventory fingerprint unchanged");
                        var metadata=new FirefoxVendorMetadata(http);var latest=await metadata.ReadLatestAsync(ct);
                        Check(catalog.VendorTarget?.Version==latest&&SelectedExecutionTarget.For(row)?.Version==latest,"Actual resolver selects current official Mozilla latest");
                        Check(catalog.Latest is not null&&catalog.Observations.Any(x=>x.Binding.ProviderId=="winget"&&x.Version==catalog.Latest.Version),"Original native observation retained separately");
                        if(catalog.VendorTarget is {} target&&app.FirefoxInstallation is {} proof)
                        {
                            // Metadata receipt only; no backend/environment with an Execute method is constructed.
                            var receipt=await metadata.PrepareAsync(target,proof,ct);
                            var review=new AppUpdateReview(row,"Mozilla Corporation",[],[],false,DateTimeOffset.UtcNow){SelectionMode=NativeSelectionMode.FirefoxVendorReleaseV1,RequiresAdministratorApproval=true,VendorReceipt=receipt,InstallerSignature=FirefoxVendorPolicy.Fingerprint(receipt)};
                            FirefoxVendorBackend.RequireReview(review);
                            Check(receipt.Valid(app,DateTimeOffset.UtcNow),"Metadata-only review coherently binds actual row, target and recipe");
                            vendor=new{Latest=latest,Selected=target.Version,receipt.Url,receipt.Size,receipt.Sha512,ReviewFingerprint=review.Fingerprint,PhysicalProofFingerprint=FirefoxVendorPolicy.Fingerprint(proof),proof.Architecture,proof.Locale,proof.RegisterDefaultAgent};
                        }
                    }
                    if(sample.Label=="AppInstaller")
                    {
                        var target=UpdaterDependencyPolicy.Bind(app,ManifestResolver.PublicSourceId,UpdaterDependencyPolicy.Package,"1.29.380");
                        Check(target is not null,"Current App Installer row admits reviewed 1.29.380 -> 1.29.380.0 profile");
                        if(target is not null){var os=new WindowsDependencyRegistration();var states=await os.ReadAsync(target,ct);dependency=new{Profile=target.Version,Activated=UpdaterDependencyPolicy.Activated(target,os.UserSid,states),Registrations=states.Select(x=>new{x.Name,x.Version,x.Architecture,x.Healthy,x.Staged,x.MainPackage})};}
                    }
                    reports.Add(new{sample.Label,app.Identity,app.InstalledVersion,app.ProductCode,app.Scope,app.Architecture,NativeChannel=app.Channel,app.Origins,WitnessKinds=app.IdentityEvidence.Select(x=>x.Kind),NativeTarget=catalog.Latest?.Version,SelectedTarget=SelectedExecutionTarget.For(row)?.Version,Outcome=catalog.Outcome.ToString(),CopyState=catalog.InstalledCopy?.State.ToString(),CopyReason=catalog.InstalledCopy?.Reason,CanReview=AppUpdateEligibility.CanReview(row,DateTimeOffset.UtcNow),HasPage=RowPresentation.HasPageAction(row,DateTimeOffset.UtcNow),Vendor=vendor,Dependency=dependency,DiagnosticStages=failures});
                }
                catch(Exception error){Check(false,sample.Label+": "+error.GetType().Name+": "+error.Message);}
            }
            reports.Add(new{CoverageWarnings=inventory.CoverageWarnings});
        }
        catch(Exception error){Check(false,error.GetType().Name+": "+error.Message);}
        await File.WriteAllTextAsync(Path.Combine(directory,"owner-readonly.json"),JsonSerializer.Serialize(new{Checks=checks,Reports=reports,ExecutorRegistered=false,RecoveryRegistered=false,OwnerJournalAccess=false,InstallerBodyRequests=transport.InstallerBodyRequests,InstallerLaunches=0,SourceAgreementAcceptance=false,MetadataRequests=transport.Requests},new JsonSerializerOptions{WriteIndented=true}));
        return checks.Any(x=>x.StartsWith("FAIL:"))?1:0;
    }
    private sealed class MetadataOnlyTransport:DelegatingHandler
    {
        internal int InstallerBodyRequests;internal List<string> Requests {get;}=[];
        internal MetadataOnlyTransport():base(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}){}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var uri=request.RequestUri??throw new InvalidOperationException("Missing metadata URI.");
            var allowed=request.Method==HttpMethod.Get&&(uri.AbsoluteUri==FirefoxVendorMetadata.VersionsUrl||uri.Host=="archive.mozilla.org"&&uri.AbsolutePath.EndsWith("/SHA512SUMS",StringComparison.Ordinal))
                ||request.Method==HttpMethod.Head&&uri.Host=="archive.mozilla.org"&&uri.AbsolutePath.EndsWith(".exe",StringComparison.Ordinal);
            if(!allowed||uri.Scheme!="https"){if(request.Method==HttpMethod.Get&&uri.AbsolutePath.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))InstallerBodyRequests++;throw new InvalidOperationException("Diagnostic transport forbids nonmetadata requests.");}
            Requests.Add(request.Method+" "+uri.AbsoluteUri);return base.SendAsync(request,ct);
        }
    }
}
