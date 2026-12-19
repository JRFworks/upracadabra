using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Xunit;
namespace Upracadabra.Tests;

public sealed class NativeUpdatePolicyTests
{
    private static ReleaseMetadata Target => new(ManifestResolver.PublicSourceId,"Example.App","2.0","","unknown","unknown",null) {Scope="machine"};
    private static AppRow Row => new(new("product:old:machine","Example","Publisher","1.0",null,"machine","",["fixture"])
        {ProductCode="old",InstallerType="msi"}, new(MatchConfidence.High,CheckOutcome.Success,Target,VersionRelation.Greater,DateTimeOffset.UtcNow,"exact product code"),AppStatus.UpdateAvailable,false);
    [Fact] public void FreshPinAwareExactNativeTargetCanProceed()
        => Assert.True(NativeUpdatePolicy.MatchesPinAwareTarget(Target,true,Target));
    [Fact] public void DefaultFallbackCannotOverrideBlockingPin()
        => Assert.False(NativeUpdatePolicy.MatchesPinAwareTarget(Target,false,Target));
    [Fact] public void PinAllowedDifferentVersionCannotReplaceReviewedVersion()
        => Assert.False(NativeUpdatePolicy.MatchesPinAwareTarget(Target,true,Target with{Version="1.5"}));
    [Fact] public void PinCheckRequiresExactSourcePackageAndChannel()
    {
        foreach(var changed in new[]{Target with{SourceId="another"},Target with{PackageId="Another.App"},Target with{Channel="beta"}})
            Assert.False(NativeUpdatePolicy.MatchesPinAwareTarget(Target,true,changed));
        Assert.False(NativeUpdatePolicy.MatchesPinAwareTarget(Target,true,null));
    }
    [Fact] public void ExactChangedInstallationCanVerifyWithoutGuessingArchitecture()
        => Assert.True(NativeUpdatePolicy.VerifyUpdatedInstallation(Row,new("2.0","","machine","unknown","msi",true),VersionRelation.Equal));
    [Fact] public void NativeSuccessOrSideBySideVersionCannotVerifyUnchangedOriginal()
        => Assert.False(NativeUpdatePolicy.VerifyUpdatedInstallation(Row,new("1.0","","machine","unknown","msi",true),VersionRelation.Equal));
    [Fact] public void ProductCodeMigrationCannotBorrowAnotherManifestVariantsIdentifier()
        => Assert.False(NativeUpdatePolicy.VerifyUpdatedInstallation(Row,new("2.0","","machine","unknown","msi",false),VersionRelation.Equal));
    [Fact] public void UpdatedVersionInOtherScopeOrChannelCannotVerifyOriginal()
    {
        Assert.False(NativeUpdatePolicy.VerifyUpdatedInstallation(Row,new("2.0","","user","unknown","msi",true),VersionRelation.Equal));
        Assert.False(NativeUpdatePolicy.VerifyUpdatedInstallation(Row,new("2.0","beta","machine","unknown","msi",true),VersionRelation.Equal));
    }
    [Theory][InlineData(VersionRelation.Less)][InlineData(VersionRelation.Unknown)]
    public void NoncomparableOrOlderVersionCannotVerify(VersionRelation relation)
        => Assert.False(NativeUpdatePolicy.VerifyUpdatedInstallation(Row,new("2.0","","machine","unknown","msi",true),relation));
    [Theory][InlineData("x86")][InlineData("arm64")]
    public void ProvedArchitectureMustStillMatchAfterUpdate(string architecture)
    {
        var row=Row with{Installed=Row.Installed with{Architecture=architecture}};
        Assert.True(NativeUpdatePolicy.VerifyUpdatedInstallation(row,new("2.0","","machine",architecture,"msi",true),VersionRelation.Equal));
        Assert.False(NativeUpdatePolicy.VerifyUpdatedInstallation(row,new("2.0","","machine","x64","msi",true),VersionRelation.Equal));
        Assert.False(NativeUpdatePolicy.VerifyUpdatedInstallation(row,new("2.0","","machine","unknown","msi",true),VersionRelation.Equal));
    }
    [Fact] public void ChangedSelectionModeInvalidatesConsentFingerprint()
    {
        var review=new AppUpdateReview(Row,"Publisher",[],[],false,DateTimeOffset.UtcNow);
        Assert.NotEqual(review.Fingerprint,(review with{SelectionMode=NativeSelectionMode.NativeInstalledAwareV1}).Fingerprint);
    }
    [Fact] public void MetadataReceiptDoesNotAssertASelectedVariant()
    {
        var release=Target with{Architecture="x64",InstallerType="msi",IsApplicable=true,InstallerUri=new("https://example.test/installer.msi"),Sha256=new string('A',64)};
        var bound=NativeUpdatePolicy.ForNativeSelection(release,"machine");
        Assert.Equal("unknown",bound.Architecture);Assert.Equal("unknown",bound.InstallerType);
        Assert.Null(bound.IsApplicable);Assert.Null(bound.InstallerUri);Assert.Null(bound.Sha256);
        Assert.Equal("2.0",bound.Version);Assert.Equal("machine",bound.Scope);
    }
    private static string Manifest => "PackageIdentifier: Example.App\nPackageVersion: '2.0'\nInstallerType: msi\nInstallers:\n- Architecture: x86\n  InstallerUrl: https://example.test/x86.msi\n  InstallerSha256: " + new string('A',64) + "\n- Architecture: x64\n  InstallerUrl: https://example.test/x64.msi\n  InstallerSha256: " + new string('B',64) + "\nManifestType: installer\n";
    [Fact] public void MultipleVariantsCanBindMetadataWithoutSelectingOne()
    {
        var fingerprint=AppUpdateGuards.NativeManifestFingerprint(Target,Manifest);
        Assert.NotNull(fingerprint);
        Assert.NotEqual(fingerprint,AppUpdateGuards.NativeManifestFingerprint(Target,Manifest.Replace("x86.msi","changed.msi")));
    }
    [Fact] public void WrongIdentityOrUnsafeManifestCannotSupplyReviewReceipt()
    {
        Assert.Null(AppUpdateGuards.NativeManifestFingerprint(Target with{Version="3.0"},Manifest));
        Assert.Null(AppUpdateGuards.NativeManifestFingerprint(Target with{Channel="beta"},Manifest));
        Assert.Null(AppUpdateGuards.NativeManifestFingerprint(Target,Manifest.Replace("https:","http:")));
        Assert.Null(AppUpdateGuards.NativeManifestFingerprint(Target,Manifest.Replace("InstallerType: msi","Authentication:\n  AuthenticationType: microsoftEntraId")));
        Assert.Null(AppUpdateGuards.NativeManifestFingerprint(Target,Manifest.Replace("- Architecture: x86","- Architecture: x86\n  Authentication:\n    AuthenticationType: microsoftEntraId")));
    }    [Fact] public void ExactIdentifiersMatchCaseInsensitively()
        => Assert.True(AppUpdateGuards.MatchesInstalledIdentifiers("{OLD}",null,["{old}"],[]));
    [Fact] public void CoexistingProductCodesOrWrongPackageFamilyCannotAuthorizeAnInstance()
    {
        Assert.False(AppUpdateGuards.MatchesInstalledIdentifiers("old",null,["new"],[]));
        Assert.False(AppUpdateGuards.MatchesInstalledIdentifiers("old",null,["old","new"],[]));
        Assert.False(AppUpdateGuards.MatchesInstalledIdentifiers(null,"expected",[],["other"]));
        Assert.False(AppUpdateGuards.MatchesInstalledIdentifiers(null,null,["old"],[]));
    }    [Fact] public void ChangedProviderBindingInvalidatesNativeConsent()
    {
        var row=Row with{Catalog=Row.Catalog with{NativeBinding=new("winget",Target.SourceId,Target.PackageId,"",Row.Installed.Identity,"machine",null,"old",null)}};
        var review=new AppUpdateReview(row,"Publisher",[],[],false,DateTimeOffset.UtcNow);
        var changed=row with{Catalog=row.Catalog with{NativeBinding=row.Catalog.NativeBinding! with{SourceId="other"}}};
        Assert.NotEqual(review.Fingerprint,(review with{Row=changed}).Fingerprint);
    }}
