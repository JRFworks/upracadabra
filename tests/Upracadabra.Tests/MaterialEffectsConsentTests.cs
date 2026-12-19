using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;
public class MaterialEffectsConsentTests
{
    internal sealed class Adapter : IAppUpdateBackend, IMaterialEffectsGrantIssuer, IConfirmedUpdateBatchBackend
    {
        public MaterialEffectsDescription? Effects = new("fixture-v1", "This update enables anonymous diagnostics.", "Synthetic adapter details.", @"C:\Fixture App");
        public Func<AppUpdateReview,AppUpdateReview>? Change;
        public int Applies, Scopes;
        public AppUpdateReview? Applied;
        public Task<AppUpdateReview> PrepareAsync(AppRow row, IReadOnlyList<UpdateAgreement>? terms, CancellationToken ct)
        {var r = new AppUpdateReview(row, "Fixture", [], [], false, DateTimeOffset.UtcNow) { MaterialEffects = Effects, SelectionMode=NativeSelectionMode.NativeInstalledAwareV1 };return Task.FromResult(Change?.Invoke(r) ?? r);}
        public AppUpdateReview AuthorizeEffects(AppUpdateReview fresh,MaterialEffectsGrant grant)
        {var r=fresh with {MaterialConsent=grant};MaterialEffectsPolicy.RequireGrant(r);return r;}
        public Task<AppUpdateResult> ApplyAsync(AppUpdateReview review,IProgress<AppUpdateProgress> progress,CancellationToken ct)
        {Applies++;Applied=review;return Task.FromResult(new AppUpdateResult(true,"Inert success","Ok"));}
        public IAsyncDisposable BeginConfirmedBatch(IReadOnlyList<AppUpdateReview> reviews){Scopes++;return EmptyUpdateBatchScope.Instance;}
    }
    static AppRow Row => BatchElevationTests.Review().Row;
    static readonly IProgress<AppUpdateProgress> Single = new Progress<AppUpdateProgress>();
    static readonly IProgress<BatchUpdateProgress> Batch = new Progress<BatchUpdateProgress>();
    [Fact] public async Task GenericAdapterMissingConsentCannotApply()
    {var b=new Adapter();var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(Row,null,default);await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(r,r.Fingerprint,Single,default));Assert.Equal(0,b.Applies);Assert.Equal(0,b.Scopes);}
    [Theory][InlineData(false)][InlineData(true)] public async Task VersionOnlyReviewCannotAcquireEffectsAfterYes(bool batch)
    {var b=new Adapter{Effects=null};if(batch){var c=new BatchUpdateCoordinator(b);var p=await c.PrepareAsync([Row],default);b.Effects=new("added","New visible effect","Details","Installation");var result=await c.ConfirmAsync(p,p.CreateConfirmation(),Batch,default);Assert.Equal(BatchItemDisposition.NeedsReview,result.Items[0].Disposition);}else{var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(Row,null,default);b.Effects=new("added","New visible effect","Details","Installation");await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(r,r.Fingerprint,Single,default));}Assert.Equal(0,b.Applies);}
    [Fact] public async Task GenericHelperRequiresEffectsConsent()
    {var b=new Adapter();var r=await b.PrepareAsync(Row,null,default);Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([r]));}
    static DisplayedEffectsConsent Consent(AppUpdateReview r)=>new(r,MaterialEffectsPolicy.Digest(r));
    [Theory][InlineData("accepted")][InlineData("copy")][InlineData("digest")][InlineData("text")][InlineData("details")][InlineData("root")][InlineData("version")][InlineData("member")][InlineData("expired")]
    public async Task SingleBindsExactlyWhatWasDisplayed(string fault)
    {
        var b=new Adapter();var clock=new Clock();var c=new AppUpdateCoordinator(b,clock);var r=await c.PrepareAsync(Row,null,default);var consent=Consent(r);
        if(fault=="copy")consent=consent with{DisplayedReview=r with{}};
        if(fault=="digest")consent=consent with{EffectsDigest=new('B',64)};
        if(fault=="expired")clock.Now+=TimeSpan.FromMinutes(6);
        if(fault is "text" or "details" or "root")b.Effects=fault switch{"text"=>b.Effects! with{Summary="Changed consequence"},"details"=>b.Effects! with{Details="Changed supporting facts"},_=>b.Effects! with{Installation=@"C:\Other App"}};
        if(fault=="version")b.Change=x=>x with{Row=x.Row with{Catalog=x.Row.Catalog with{Latest=x.Row.Catalog.Latest! with{Version="3.0"}}}};
        if(fault=="member")b.Change=x=>x with{Row=x.Row with{Installed=x.Row.Installed with{Identity="other",ProductCode="other"}}};
        if(fault=="accepted")
        {Assert.True((await c.ConfirmAsync(r,r.Fingerprint,Single,default,consent)).VerifiedUpdated);MaterialEffectsPolicy.RequireGrant(b.Applied!);await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(r,r.Fingerprint,Single,default,consent));Assert.Equal(1,b.Applies);}
        else {await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(r,r.Fingerprint,Single,default,consent));Assert.Equal(0,b.Applies);Assert.Equal(0,b.Scopes);}
    }
    sealed class Clock:TimeProvider{public DateTimeOffset Now=DateTimeOffset.UtcNow;public override DateTimeOffset GetUtcNow()=>Now;}
    [Theory][InlineData("accepted")][InlineData("missing")][InlineData("copy")][InlineData("queue")][InlineData("member")][InlineData("text")]
    public async Task BatchBindsEveryReadyDisplayedMember(string fault)
    {
        var b=new Adapter();var c=new BatchUpdateCoordinator(b);var rows=new[]{Row,BatchElevationTests.Review("Fixture.B").Row};var p=await c.PrepareAsync(rows,default);
        var consents=p.Items.ToDictionary(x=>x.Key,x=>Consent(x.Review!));var confirmation=p.CreateConfirmation();
        if(fault=="missing")consents.Remove(p.Items[1].Key);
        if(fault=="copy")consents[p.Items[0].Key]=Consent(p.Items[0].Review! with{});
        if(fault=="queue")confirmation=confirmation with{QueueFingerprint=new('B',64)};
        if(fault=="member")consents[p.Items[1].Key]=consents[p.Items[0].Key];
        if(fault=="text")b.Effects=b.Effects! with{Summary="Changed batch consequence"};
        if(fault is "missing" or "copy" or "queue" or "member")await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(p,confirmation,Batch,default,effectsConsents:consents));
        else {var result=await c.ConfirmAsync(p,confirmation,Batch,default,effectsConsents:consents);Assert.Equal(fault=="accepted"?2:0,result.AttemptedCount);if(fault=="text")Assert.All(result.Items,x=>Assert.Equal(BatchItemDisposition.NeedsReview,x.Disposition));await Assert.ThrowsAsync<InvalidOperationException>(()=>c.ConfirmAsync(p,confirmation,Batch,default,effectsConsents:consents));}
        Assert.Equal(fault=="accepted"?2:0,b.Applies);
    }
    [Theory][InlineData("accepted")][InlineData("missing")][InlineData("effects")][InlineData("text")][InlineData("details")][InlineData("root")][InlineData("version")][InlineData("member")][InlineData("queue")][InlineData("nonce")]
    public async Task GenericSealedHelperBindsAndConsumesExactEffects(string fault)
    {
        var b=new Adapter();var r=await b.PrepareAsync(Row,null,default);var g=MaterialEffectsPolicy.Grant(r,Consent(r),Guid.NewGuid(),r.Fingerprint);r=b.AuthorizeEffects(r,g);
        r=fault switch {"missing"=>r with{MaterialConsent=null},"effects"=>r with{MaterialEffects=null},"text"=>r with{MaterialEffects=r.MaterialEffects! with{Summary="Changed"}},"details"=>r with{MaterialEffects=r.MaterialEffects! with{Details="Changed"}},"root"=>r with{MaterialEffects=r.MaterialEffects! with{Installation="Other"}},"version"=>r with{Row=r.Row with{Catalog=r.Row.Catalog with{Latest=r.Row.Catalog.Latest! with{Version="3.0"}}}},"member"=>r with{MaterialConsent=g with{MemberKey="other"}},"queue"=>r with{MaterialConsent=g with{QueueFingerprint="invalid"}},"nonce"=>r with{MaterialConsent=g with{ConfirmationId=Guid.Empty}},_=>r};
        if(fault!="accepted"){Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([r]));return;}
        var batch=new ConfirmedUpdateBatch([r]);var frozen=new ConfirmedUpdateBatch(batch.Reviews,batch.ConfirmedAt,batch.Id);var claim=frozen.Claim(r.Fingerprint);MaterialEffectsPolicy.RequireGrant(claim);Assert.Equal(r.Fingerprint,claim.Fingerprint);Assert.Throws<InvalidOperationException>(()=>frozen.Claim(r.Fingerprint));Assert.Throws<InvalidOperationException>(()=>new ConfirmedUpdateBatch([r],id:Guid.NewGuid()));
    }
    [Theory][InlineData(false)][InlineData(true)] public async Task NoEffectsKeepOriginalSingleAndBatchBehavior(bool batch)
    {var b=new Adapter{Effects=null};if(batch){var c=new BatchUpdateCoordinator(b);var p=await c.PrepareAsync([Row],default);Assert.Equal(1,(await c.ConfirmAsync(p,p.CreateConfirmation(),Batch,default)).AttemptedCount);}else{var c=new AppUpdateCoordinator(b);var r=await c.PrepareAsync(Row,null,default);Assert.True((await c.ConfirmAsync(r,r.Fingerprint,Single,default)).VerifiedUpdated);}Assert.Null(b.Applied!.MaterialConsent);Assert.Equal(1,b.Applies);}
    [Fact] public async Task GenericRouterDoesNotInspectProviderIdentityAndRejectsCopiedIssuance()
    {
        var b=new Adapter();var row=Row;row=row with{Catalog=row.Catalog with{NativeBinding=new("fixture-provider",row.Catalog.Latest!.SourceId,row.Catalog.Latest.PackageId,"",row.Installed.Identity,row.Installed.Scope,row.Installed.Architecture,row.Installed.ProductCode,null){InstalledVersion=row.Installed.InstalledVersion}}};
        var router=new AppUpdateBackendRouter([new("fixture-provider",row.Catalog.Latest!.SourceId,b)]);var r=await router.PrepareAsync(row,null,default);var g=MaterialEffectsPolicy.Grant(r,Consent(r),Guid.NewGuid(),r.Fingerprint);
        Assert.Throws<InvalidOperationException>(()=>router.AuthorizeEffects(r with{},g));var authorized=router.AuthorizeEffects(r,g);Assert.Throws<InvalidOperationException>(()=>router.AuthorizeEffects(r,g));await Assert.ThrowsAsync<InvalidOperationException>(()=>router.ApplyAsync(authorized with{},Single,default));Assert.True((await router.ApplyAsync(authorized,Single,default)).VerifiedUpdated);await Assert.ThrowsAsync<InvalidOperationException>(()=>router.ApplyAsync(authorized,Single,default));Assert.Equal(1,b.Applies);
    }
    [Fact] public async Task NullNewFieldsDoNotAlterHistoricalReviewFingerprintOrSerialization()
    {
        var r=BatchElevationTests.Review();var json=System.Text.Json.JsonSerializer.Serialize(r);Assert.DoesNotContain("MaterialEffects",json);Assert.DoesNotContain("MaterialConsent",json);
        var roundtrip=System.Text.Json.JsonSerializer.Deserialize<AppUpdateReview>(json)!;Assert.Equal(r.Fingerprint,roundtrip.Fingerprint);
        var b=new Adapter();var effects=await b.PrepareAsync(Row,null,default);Assert.NotEqual(effects.Fingerprint,(effects with{MaterialEffects=null}).Fingerprint);
    }

}
