using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;
namespace Upracadabra.Tests;
public sealed class NativeSuccessorIntegrationTests
{
 private static readonly string Old="{52413A09-ACA4-4371-A35E-8BB58BC2E13A}",New="{4EF7967E-A6AE-4EA6-80F8-448F03B4C0B4}",Family="{11111111-2222-3333-4444-555555555555}";
 private static AppRow Reviewed=>new(new("product:"+Old+":machine","Example CLI","Example, Inc.","2.93.0",null,"machine","",["native","registry"]){ProductCode=Old,InstallerType="msi"},new(MatchConfidence.High,CheckOutcome.Success,new(ManifestResolver.PublicSourceId,"Example.Cli","2.102.0","","unknown","unknown",null){Scope="machine"},VersionRelation.Greater,DateTimeOffset.UtcNow,"exact"),AppStatus.UpdateAvailable,false);
 private static MsiUpgradeIdentity Before=>new(Old,Family,"Example CLI","Example, Inc.","2.93.0","x64","machine");
 private static NativeSuccessorObservation After=>new(ManifestResolver.PublicSourceId,"Example.Cli",New,new("2.102.0","","machine","unknown","msi",true),new(New,Family,"Example CLI","Example, Inc.","2.102.0","x64","machine"),1,1,false,false,VersionRelation.Equal,VersionRelation.Greater);
 [Fact]public async Task ChangedProductCodeMajorUpgradeVerifiesThroughNativeCompletion()
 {
  var result=await NativeUpdateOperationRunner.RunAsync(_=>new(Task.FromResult(new NativeInstallOutcome("Ok")),()=>null,()=>throw new Exception("No cancellation")),
   native=>Task.FromResult(new AppUpdateResult(NativeSuccessorPolicy.Verify(Reviewed,Before,After),"Checked fresh successor",native.Status)),new Progress<AppUpdateProgress>(),default);
  Assert.True(result.VerifiedUpdated);Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted,result.CompletionEvidence);
 }
 [Fact]public void GenericPackageAndKnownArchitectureUseTheSameSuccessorProof()
 {
  var row=Reviewed with{Installed=Reviewed.Installed with{Architecture="x64"},Catalog=Reviewed.Catalog with{Latest=Reviewed.Catalog.Latest! with{PackageId="Other.Vendor.Tool"}}};
  Assert.True(NativeSuccessorPolicy.Verify(row,Before,After with{PackageId="Other.Vendor.Tool",Facts=After.Facts with{Architecture="x64"}}));
 }
 [Theory][InlineData("old-present")][InlineData("ambiguous-local")][InlineData("side-by-side")][InlineData("truncated")][InlineData("source")][InlineData("package")][InlineData("family")][InlineData("publisher")][InlineData("name")][InlineData("scope")][InlineData("architecture")][InlineData("channel")][InlineData("downgrade")][InlineData("target-older")][InlineData("unknown-comparison")][InlineData("no-msi")][InlineData("wrong-code")][InlineData("wrong-local-version")][InlineData("uncorrelated")][InlineData("wrong-before")]
 public void UnsupportedOrAmbiguousTransitionNeverBecomesSuccess(string variant)
 {
  var before=Before;var after=After;
  after=variant switch{
   "old-present"=>after with{OriginalRegistrationPresent=true},"ambiguous-local"=>after with{ExactLocalMatches=2},"side-by-side"=>after with{RelatedInstalledProducts=2},"truncated"=>after with{SearchTruncated=true},
   "source"=>after with{SourceId="other"},"package"=>after with{PackageId="Other.App"},"family"=>after with{MsiIdentity=after.MsiIdentity! with{UpgradeCode="{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}"}},
   "publisher"=>after with{MsiIdentity=after.MsiIdentity! with{Publisher="Other"}},"name"=>after with{MsiIdentity=after.MsiIdentity! with{Name="Another component"}},
   "scope"=>after with{Facts=after.Facts with{Scope="user"}},"architecture"=>after with{MsiIdentity=after.MsiIdentity! with{Architecture="x86"}},
   "channel"=>after with{Facts=after.Facts with{Channel="beta"}},"downgrade"=>after with{ComparedToPrior=VersionRelation.Less},"target-older"=>after with{ComparedToTarget=VersionRelation.Less},
   "unknown-comparison"=>after with{ComparedToPrior=VersionRelation.Unknown},"no-msi"=>after with{MsiIdentity=null},"wrong-code"=>after with{ProductCode="{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}"},
   "wrong-local-version"=>after with{Facts=after.Facts with{Version="2.93.0"}},"uncorrelated"=>after with{Facts=after.Facts with{IdentifiersMatch=false}},_=>after};
  if(variant=="wrong-before")before=before with{ProductCode=New};
  Assert.False(NativeSuccessorPolicy.Verify(Reviewed,before,after));
 }
}
