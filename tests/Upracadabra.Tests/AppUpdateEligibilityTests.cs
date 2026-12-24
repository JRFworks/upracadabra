using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Refresh;
using Xunit;

namespace Upracadabra.Tests;

public sealed class AppUpdateEligibilityTests
{
    private static AppRow Eligible => NativeScanFixture.Available(new(
        new("product:{01234567-89AB-CDEF-0123-456789ABCDEF}:user", "Fixture app", "Fixture publisher", "1.0", "x64", "user", "", ["fixture"])
        {ProductCode="{01234567-89AB-CDEF-0123-456789ABCDEF}",InstallerType="msi",CatalogPackageId="Fixture.App"},
        new(MatchConfidence.High,CheckOutcome.Success,
            new(ManifestResolver.PublicSourceId,"Fixture.App","2.0","","x64","msi",null){Scope="user",IsApplicable=true},
            VersionRelation.Greater,DateTimeOffset.UtcNow,"exact fixture"),AppStatus.UpdateAvailable,false));

    private static MainWindowViewModel Vm(AppRow row)
    {
        var vm=new MainWindowViewModel(new RefreshCoordinator(new EmptyInventory(),new NoResolver()));
        vm.SetSnapshot(new([row],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));return vm;
    }
    private static bool CanApply(MainWindowViewModel vm,AppRow row) => vm.CanApplyUpdate(row);
#if STORE_PACKAGE
    private static AppRow LinuxSubsystem()
    {
        var example = Eligible;
        const string family = "MicrosoftCorporationII.WindowsSubsystemForLinux_8wekyb3d8bbwe";
        return NativeScanFixture.Available(example with {
            Installed = example.Installed with { Identity = "pfn:" + family, ProductCode = null,
                PackageFamilyName = family, InstallerType = "msix", CatalogPackageId = "Microsoft.WSL",
                Name = "Windows Subsystem for Linux" },
            Catalog = example.Catalog with { Latest = example.Catalog.Latest! with {
                PackageId = "Microsoft.WSL", InstallerType = "msix" } }
        });
    }
    [Fact] public void WindowsServicedUpdateRemainsVisibleOutsideBatch()
    {
        var row = LinuxSubsystem();
        var now = DateTimeOffset.UtcNow;
        var vm = Vm(row);
        var other = Eligible;
        vm.SetSnapshot(new([row,other],[],now,now,true));
        Assert.True(RowPresentation.HasNewerObservation(row,now));
        Assert.False(vm.CanApplyUpdate(row));
        Assert.Equal(other.Installed.Identity, Assert.Single(vm.AutomaticUpdateQueue).Installed.Identity);
        Assert.Equal("Update guide",RowPresentation.PageActionLabel(row,now));
        Assert.True(vm.TryGetDownloadUri(MainWindowViewModel.RowKey(row),out var uri));
        Assert.Equal("https://learn.microsoft.com/en-us/windows/wsl/basic-commands#update-wsl",uri!.AbsoluteUri);
    }
    [Fact] public void WindowsGuideRecognizesNormalizedFamily()
    {
        var row = LinuxSubsystem();
        row = NativeScanFixture.Available(row with {
            Installed = row.Installed with { PackageFamilyName = row.Installed.PackageFamilyName!.ToLowerInvariant() }
        });
        Assert.Equal("Update guide",RowPresentation.PageActionLabel(row,DateTimeOffset.UtcNow));
        Assert.Equal("https://learn.microsoft.com/en-us/windows/wsl/basic-commands#update-wsl",
            RowPresentation.GetPageUri(row,DateTimeOffset.UtcNow)?.AbsoluteUri);
    }
    [Fact] public void WindowsGuideRequiresCurrentMatchingIdentity()
    {
        var row = LinuxSubsystem();
        var now = DateTimeOffset.UtcNow;
        Assert.Null(RowPresentation.GetPageUri(row with { IsStale = true },now));
        Assert.Null(RowPresentation.GetPageUri(row with { Installed = row.Installed with { PackageFamilyName = "Other" } },now));
        Assert.Null(RowPresentation.GetPageUri(row with { Catalog = row.Catalog with { IdentityConflict = true } },now));
    }
#endif
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEarlierAttemptCannotSlipBackIntoUpdateAll(bool restart)
    {
        var row = Eligible;
        var other = NativeScanFixture.Available(row with { Installed = row.Installed with {
            Identity = "product:other:machine", ProductCode = "other", Scope = "machine" },
            Catalog = row.Catalog with { Latest = row.Catalog.Latest! with { Scope = "machine" } } });
        var now = DateTimeOffset.UtcNow;
        var release = row.Catalog.Latest!;
        var plan = new UpdatePlanCandidate("winget", UpdatePlanningRequest.Fingerprint(row.Installed),
            new(release.PackageId, release.Version, release.Channel, ReleaseAuthority.CommunityCatalog),
            release.SourceId, release.PackageId, release.Version, "1.0", "user", "x64", VersionRelation.Greater,
            UpdateExecutionAuthority.NativeInstalledBinding, now.AddSeconds(-3));
        var held = new UpdateJournalAttempt(Guid.NewGuid(), row.Installed, plan, now.AddSeconds(-2), now.AddSeconds(-1),
            UpdateCompletionEvidence.NativeOperationCompleted, new("Ok", 0, 0, restart));
        var vm = new MainWindowViewModel(new(new EmptyInventory(), new NoResolver()), attempts: new History(held));
        try
        {
            await vm.RefreshAsync();
            vm.SetSnapshot(new([row, other], [], now, now, true));
            Assert.Equal(other.Installed.Identity, Assert.Single(vm.AutomaticUpdateQueue).Installed.Identity);
            Assert.Equal(2, vm.UpdateCount);
            Assert.Equal(!restart, vm.CanApplyUpdate(row));
            Assert.True(vm.CanApplyUpdate(other));
            Assert.True(vm.TrySaveOptions(vm.Options with { ConfirmIndividualUpdates = false }));
            var previous = vm.VisibleApps.Single(item => item.Installed.Identity == row.Installed.Identity);
            Assert.Equal(restart ? PreviousUpdate.Restart : PreviousUpdate.ReviewIndividually, previous.FollowUp);
            Assert.False(vm.CanStartDirectly(previous));
            Assert.True(vm.CanStartDirectly(vm.VisibleApps.Single(item => item.Installed.Identity == other.Installed.Identity)));
        }
        finally { vm.StopDependencyChecks(); }
    }

    private sealed class History(UpdateJournalAttempt held) : IUpdateAttemptJournal
    {
        public Task<UpdateJournalReadResult> ReadAsync(CancellationToken token) =>
            Task.FromResult(new UpdateJournalReadResult(UpdateJournalState.NeedsReconciliation, [held], ""));
        public Task<UpdateJournalWriteResult> BeginAsync(UpdatePlanningRequest request, UpdatePlanCandidate target,
            CancellationToken token) => throw new InvalidOperationException();
        public Task<UpdateJournalWriteResult> RecordTerminalObservationAsync(Guid id, CancellationToken token) =>
            throw new InvalidOperationException();
    }

    [Fact] public void FreshExactApplicablePublicMatchCanBeReviewed()
    {var row=Eligible;row=NativeScanFixture.Available(row);Assert.True(CanApply(Vm(row),row));}
    [Fact] public void CachedStaleMatchCannotBeApplied()
    {var row=Eligible with{IsStale=true};Assert.False(CanApply(Vm(row),row));}
    [Fact] public void ASourceWithTheSameFriendlyNameIsNotTrusted()
    {var row=Eligible with{Catalog=Eligible.Catalog with{Latest=Eligible.Catalog.Latest! with{SourceId="winget"}}};Assert.False(CanApply(Vm(row),row));}
    [Fact] public void AmbiguousInstalledVersionCannotBeApplied()
    {var row=Eligible with{Installed=Eligible.Installed with{ConflictingVersions=true}};Assert.False(CanApply(Vm(row),row));}
    [Fact] public void UndeclaredManifestScopeCanReachNativeReviewForKnownInstallationScope()
    {var row=Eligible with{Catalog=Eligible.Catalog with{Latest=Eligible.Catalog.Latest! with{Scope="unknown"}}};row=NativeScanFixture.Available(row);Assert.True(CanApply(Vm(row),row));}
    [Fact] public void UnknownInstalledScopeCannotBeApplied()
    {var row=Eligible with{Installed=Eligible.Installed with{Scope=null}};Assert.False(CanApply(Vm(row),row));}
    [Fact] public void ChannelMigrationCannotBeApplied()
    {var row=Eligible with{Catalog=Eligible.Catalog with{Latest=Eligible.Catalog.Latest! with{Channel="beta"}}};Assert.False(CanApply(Vm(row),row));}
    [Fact] public void MissingCorroboratingInstalledIdentifierCannotBeApplied()
    {var row=Eligible with{Installed=Eligible.Installed with{ProductCode=null}};Assert.False(CanApply(Vm(row),row));}
    [Fact] public void GenericInstallerPreviewCannotVetoNativeReview()
    {var row=Eligible with{Catalog=Eligible.Catalog with{Latest=Eligible.Catalog.Latest! with{IsApplicable=false}}};row=NativeScanFixture.Available(row);Assert.True(CanApply(Vm(row),row));}
    [Fact] public void RefreshCannotBorrowAnotherRowsUpdateIdentity()
    {var row=Eligible;var vm=Vm(row);vm.SetSnapshot(new([],[],DateTimeOffset.UtcNow,DateTimeOffset.UtcNow,true));Assert.False(CanApply(vm,row));}
    [Fact] public void LocalArpIdentifierDoesNotOverrideAnExactCorroboratedRemoteMatch()
    {var row=Eligible with{Installed=Eligible.Installed with{CatalogPackageId="Local uninstall registry identifier"}};row=NativeScanFixture.Available(row);Assert.True(CanApply(Vm(row),row));}
    [Fact] public void ExactCorrelatedRowDoesNotNeedAHistoricalInstalledVersionManifestToReachNativeReview()
    {var row=Eligible with{Installed=Eligible.Installed with{Architecture=null},Catalog=Eligible.Catalog with{Latest=Eligible.Catalog.Latest! with{Architecture="unknown",Scope="unknown",InstallerType="unknown",IsApplicable=null}}};row=NativeScanFixture.Available(row);Assert.True(CanApply(Vm(row),row));}
    [Theory][InlineData("exe","nullsoft")][InlineData("exe","inno")][InlineData("exe","burn")][InlineData("msi","wix")]
    public void NativeCompatibleInstallerTechnologyCanBeReviewed(string installedType,string selectedType)
    {var row=Eligible with{Installed=Eligible.Installed with{InstallerType=installedType},Catalog=Eligible.Catalog with{Latest=Eligible.Catalog.Latest! with{InstallerType=selectedType}}};row=NativeScanFixture.Available(row);Assert.True(CanApply(Vm(row),row));}
    [Fact] public void MsixFamilyCanReachCurrentUserScopeProofDuringNativeReview()
    {var row=Eligible with{Installed=Eligible.Installed with{ProductCode=null,PackageFamilyName="Example_family",Scope=null,Architecture=null,InstallerType="msix"},Catalog=Eligible.Catalog with{Latest=Eligible.Catalog.Latest! with{Scope="unknown",Architecture="unknown",InstallerType="unknown",IsApplicable=null}}};row=NativeScanFixture.Available(row);Assert.True(CanApply(Vm(row),row));}
    [Fact] public void GenericPreviewScopeCannotVetoNativeReview()
    {var row=Eligible with{Catalog=Eligible.Catalog with{Latest=Eligible.Catalog.Latest! with{Scope="machine"}}};row=NativeScanFixture.Available(row);Assert.True(CanApply(Vm(row),row));}
    [Fact] public void GenericPreviewTechnologyCannotVetoNativeReview()
    {var row=Eligible with{Installed=Eligible.Installed with{InstallerType="exe"}};row=NativeScanFixture.Available(row);Assert.True(CanApply(Vm(row),row));}
    private sealed class EmptyInventory:IInventoryReader
    {public Task<InventorySnapshot> ReadAsync(CancellationToken ct)=>Task.FromResult(new InventorySnapshot([],[],DateTimeOffset.UtcNow));}
    private sealed class NoResolver:ICatalogResolver
    {public Task<CatalogResult> ResolveAsync(InstalledApp app,CancellationToken ct)=>throw new InvalidOperationException("Local eligibility cannot query a catalog.");}
}
