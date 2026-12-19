using System.IO.Pipes;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Platform.Windows.AppUpdates.Elevation;
using Xunit;
namespace Upracadabra.Tests;
public class FirefoxVendorTransportTests
{
    [Fact(Timeout=10000)]public async Task ChangedGrantCannotPassOriginalAuthenticatedWorkerSeal()
    {
        var name="Upracadabra.MaterialConsentInert."+Guid.NewGuid().ToString("N");
        await using var parent=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        await using var child=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);
        await Task.WhenAll(parent.WaitForConnectionAsync(),child.ConnectAsync()).WaitAsync(TimeSpan.FromSeconds(3));
        var review=await FirefoxVendorExecutionTests.ReviewAsync();var authority=new ConfirmedUpdateBatch([review]);var changed=review with{MaterialConsent=review.MaterialConsent! with{QueueFingerprint=new('B',64)}};
        var envelope=ElevationBatchSeal.Envelope(authority) with{Reviews=[changed]};var calls=0;
        var worker=new ElevationWorkerSession((_,_,_)=>{calls++;return Task.FromResult(new AppUpdateResult(true,"Never reached","Ok"));},ElevationBatchSeal.Digest(authority)).RunAsync(child,default);
        await using(var wire=new ElevationWire(parent)){await wire.SendAsync(new("begin"){Batch=envelope});await worker.WaitAsync(TimeSpan.FromSeconds(3));}
        Assert.Equal(0,calls);
    }
    [Fact(Timeout=10000)]public async Task SealedPipeKeepsSequentialNativeAndVendorAuthoritySeparate()
    {
        var name="Upracadabra.FirefoxInert."+Guid.NewGuid().ToString("N");
        await using var parent=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        await using var child=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);
        await Task.WhenAll(parent.WaitForConnectionAsync(),child.ConnectAsync()).WaitAsync(TimeSpan.FromSeconds(3));
        var native=BatchElevationTests.Review();var vendor=await FirefoxVendorExecutionTests.ReviewAsync();var batch=new ConfirmedUpdateBatch([native,vendor]);var seen=new List<NativeSelectionMode>();
        var worker=new ElevationWorkerSession((review,_,_)=>
        {
            seen.Add(review.SelectionMode);
            if(review.SelectionMode==NativeSelectionMode.FirefoxVendorReleaseV1){FirefoxVendorBackend.RequireReview(review);Assert.Equal("158.0",review.VendorReceipt!.Target.Version);}
            else{Assert.Null(review.VendorReceipt);Assert.Equal("Fixture.A",review.Row.Catalog.Latest!.PackageId);}
            return Task.FromResult(new AppUpdateResult(true,"Inert verified","Ok"));
        },ElevationBatchSeal.Digest(batch)).RunAsync(child,default);
        await using(var session=await ElevationPipeSession.ConnectAsync(parent,batch,default))
        {Assert.True((await session.ApplyAsync(native.Fingerprint,new FirefoxVendorExecutionTests.Sink(),default)).VerifiedUpdated);Assert.True((await session.ApplyAsync(vendor.Fingerprint,new FirefoxVendorExecutionTests.Sink(),default)).VerifiedUpdated);var replay=await session.ApplyAsync(vendor.Fingerprint,new FirefoxVendorExecutionTests.Sink(),default);Assert.Equal(UpdateCompletionEvidence.NoMutation,replay.CompletionEvidence);}
        await worker.WaitAsync(TimeSpan.FromSeconds(3));Assert.Equal(new[]{NativeSelectionMode.NativeInstalledAwareV1,NativeSelectionMode.FirefoxVendorReleaseV1},seen);
    }
}
