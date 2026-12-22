using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Upracadabra.App;
using Upracadabra.Core.AppUpdates;
using Upracadabra.Core.Catalog;
using Upracadabra.Core.Inventory;
using Upracadabra.Core.Providers;
using Upracadabra.Platform.Windows.AppUpdates;
using Xunit;

namespace Upracadabra.Tests;

public sealed class PythonMaintenanceTests
{
    // Synthetic identities and releases. No connection to the machine running the tests.
    private const string OldId = "{658CCEDB-BB37-48A9-A158-DFB3A3331001}";
    private const string NewId = "{658CCEDB-BB37-48A9-A158-DFB3A3331002}";
    private const string Family = "{658CCEDB-BB37-48A9-A158-DFB3A3331003}";
    private const string Publisher = "Python Software Foundation";
    private const string NewVersion = "3.15.9";
    private const string Digest = "8A9B0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789AB";

    internal static InstalledApp Registration(string code = OldId, string version = "3.15.7", string raw = "3.15.7150.0")
    {
        string name = $"Python {version} (64-bit)", local = @"ARP\User\X64\" + code;
        return new("product:" + code + ":user", name, Publisher, raw, null, "user", "", ["registry", "winget"])
        {
            ProductCode = code, InstallerType = "exe", CatalogPackageId = local,
            IdentityEvidence = [new("registry", code, name, Publisher, raw, "user", "64"),
                new("registry", code, name, Publisher, raw, "user", "32"),
                new("winget-arp", local, name, Publisher, raw, "user")]
        };
    }

    private sealed class Feed(string version) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://www.python.org/ftp/python/index-windows.json", request.RequestUri?.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent($$"""
                    {"versions":[{"schema":1,"id":"pythoncore-3.15-64","company":"PythonCore","tag":"3.15-64",
                      "sort-version":"{{version}}","executable":".\\python.exe","url":"https://example.invalid/ignored"}]}
                    """, Encoding.UTF8, "application/json")
            });
        }
    }

    private static PythonSetupProof Proof => new(new(OldId), new(Family), new(NewId), NewVersion,
        Digest, new string('A', 64), new string('B', 64));

    private sealed class Probe(PythonSetupProof? proof) : IPythonSetupSource
    {
        public Task<PythonSetupProof?> CheckAsync(InstalledApp installation, string version, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (installation.ProductCode != OldId || version != NewVersion) return Task.FromResult<PythonSetupProof?>(null);
            return Task.FromResult(proof);
        }
    }

    internal static Task<AppRow> VerifiedRow() => Scan(Proof);

    private static async Task<AppRow> Scan(PythonSetupProof? proof, bool available = true)
    {
        var app = Registration();
        using var http = new BoundedMetadataClient(new Feed(NewVersion));
        var resolver = new ProviderCatalogResolver(new IndependentInventoryBindingTests.EmptyCatalog(),
            [new WindowsPublisherReleases(http)], [], python: new Probe(proof));
        var catalog = available ? await resolver.ResolveAsync(app, default)
            : await resolver.ResolveAfterSourceFailureAsync(app, default);
        return AppStatusEvaluator.Evaluate(app, catalog, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task UnmatchedSignedSetupCanBeReviewedIndividuallyWithoutInventingNativeOwnership()
    {
        var row = await Scan(Proof);
        var now = DateTimeOffset.UtcNow;
        Assert.Equal(AppStatus.UpdateAvailable, row.Status);
        Assert.Null(row.Catalog.Latest);
        Assert.Null(row.Catalog.NativeBinding);
        Assert.Null(row.Catalog.InstalledCopy);
        Assert.True(RowPresentation.CanReviewHere(row, now));
        Assert.Equal(DetailRoute.Review, AppDetailsAction.For(row, now).Route);
        Assert.Equal("3.15.7", RowPresentation.InstalledVersion(row));
        Assert.Equal("3.15.9", RowPresentation.AvailableVersion(row));
        Assert.False(AppUpdateEligibility.CanBatch(row, now));
        Assert.Null(JsonSerializer.Deserialize<CatalogResult>(JsonSerializer.Serialize(row.Catalog))!.PythonSetup);
    }

    [Fact]
    public async Task IncompleteProofOrUnavailableCatalogLeavesOnlyTheMatchingOfficialPage()
    {
        var p = Proof;
        foreach (var row in new[] { await Scan(null), await Scan(p, false),
            await Scan(p with { Original = new Guid(NewId) }), await Scan(p with { Product = new Guid(OldId) }),
            await Scan(p with { Family = Guid.Empty }), await Scan(p with { Version = "3.16.0" }),
            await Scan(p with { Version = "3.15.6" }), await Scan(p with { Sha256 = "123" }),
            await Scan(p with { Layout = "" }), await Scan(p with { Registration = "" }) })
        {
            Assert.Null(row.Catalog.PythonSetup);
            Assert.False(AppUpdateEligibility.CanReview(row, DateTimeOffset.UtcNow));
            Assert.Equal(DetailRoute.Page, AppDetailsAction.For(row, DateTimeOffset.UtcNow).Route);
            Assert.Equal("https://www.python.org/downloads/release/python-3159/",
                RowPresentation.GetPageUri(row, DateTimeOffset.UtcNow)?.AbsoluteUri);
        }
    }

    [Fact]
    public async Task AChangedInstallNativeBindingOrStaleObservationInvalidatesSetup()
    {
        var row = await Scan(Proof);
        var now = DateTimeOffset.UtcNow;
        Assert.True(AppUpdateEligibility.CanReview(row, now));
        Assert.False(AppUpdateEligibility.CanReview(row, now.AddHours(7)));
        foreach (var changed in new[] { row with { IsStale = true }, row with { FollowUp = PreviousUpdate.Restart },
            row with { Installed = row.Installed with { ProductCode = NewId } },
            row with { Installed = row.Installed with { Scope = "machine" } },
            row with { Installed = row.Installed with { IdentityEvidenceIncomplete = true } },
            row with { Catalog = row.Catalog with { IdentityConflict = true } },
            row with { Catalog = row.Catalog with { Outcome = CheckOutcome.Ambiguous } },
            row with { Catalog = row.Catalog with { NativeBinding = row.Catalog.DisplayLatest!.Binding } },
            row with { Catalog = row.Catalog with { DisplayLatest = row.Catalog.DisplayLatest! with { Version = "3.16.1" } } } })
            Assert.False(AppUpdateEligibility.CanReview(changed, now));
    }

    [Fact]
    public void NativePatchRequiresTheReviewedVersionAndExactReplacementRegistration()
    {
        const string target = "3.14.9";
        var before = Registration(OldId, "3.14.7", "3.14.7150.0");
        var after = Registration(NewId, target, "3.14.9150.0");
        var proof = Proof with { Version = target };
        var now = DateTimeOffset.UtcNow;
        var latest = new ReleaseMetadata(ManifestResolver.PublicSourceId, "Python.Python.3.14", target, "", "unknown", "unknown", null)
            { Scope = "user" };
        var row = new AppRow(before, new(MatchConfidence.High, CheckOutcome.Success, latest, VersionRelation.Greater, now, "WinGet"),
            AppStatus.UpdateAvailable, false);
        var receipt = new PythonSetupCompletion(proof, UpdatePlanningRequest.Fingerprint(before), after, now);
        AppRow? Project(PythonSetupCompletion evidence, AppRow? current = null)
        {
            var result = new AppUpdateResult(true, "Verified", "Ok", InstallerCode: 0)
            {
                NativeStatus = "Ok", CompletionEvidence = UpdateCompletionEvidence.NativeOperationCompleted, PythonCompletion = evidence
            };
            return CompletedInstallation.Project(new(row, BatchItemDisposition.Updated, result.Message, result)
                { ConfirmedRow = row }, current ?? row);
        }
        var projected = Assert.IsType<AppRow>(Project(receipt));
        Assert.Equal(NewId, projected.Installed.ProductCode);
        Assert.Equal(target, RowPresentation.InstalledVersion(projected));
        Assert.Equal(AppStatus.NoNewerCatalogVersion, projected.Status);
        Assert.False(AppUpdateEligibility.CanReview(projected, now));
        Assert.Null(projected.Catalog.PythonSetup);
        Assert.Null(projected.Catalog.InstalledCopy);
        Assert.Null(Project(receipt with { Successor = before }));
        Assert.Null(Project(receipt with { Before = "unrelated" }));
        Assert.Null(Project(receipt with { Proof = proof with { Version = "3.15.9" } }));
        Assert.Null(Project(receipt with { Successor = after with { Scope = "machine" } }));
        Assert.Null(Project(receipt with { Successor = after with { ConflictingVersions = true } }));
        Assert.Null(Project(receipt with { Successor = after with { Publisher = "Other" } }));
        Assert.Null(Project(receipt with { ObservedAt = now.AddHours(-1) }));
        Assert.Null(Project(receipt, row with { IsStale = true }));
        Assert.Null(Project(receipt, row with { Catalog = row.Catalog with { Latest = latest with { Version = "3.14.10" } } }));
        Assert.False(PythonSetupPolicy.IsRegistration(before));
        Assert.False(PythonSetupPolicy.Stable(target));
    }

    [Fact]
    public async Task NativeVerificationRequiresCleanExitSignedSameLayoutAndExactNewId()
    {
        var proof = Proof with { Version = "3.14.9" };
        var original = Registration(OldId, "3.14.7", "3.14.7150.0");
        var target = new ReleaseMetadata(ManifestResolver.PublicSourceId, PythonWinGetPolicy.Package, proof.Version,
            "", "unknown", "unknown", null) { Scope = "user" };
        var row = new AppRow(original, new(MatchConfidence.High, CheckOutcome.Success, target,
            VersionRelation.Greater, DateTimeOffset.UtcNow, "WinGet"), AppStatus.UpdateAvailable, false);
        var files = new PythonInstallation(proof.Product, proof.Family, proof.Layout, new string('F', 64), @"C:\Fixture");
        var next = new PythonSuccessor(files, Registration(NewId, proof.Version, "3.14.9150.0"));
        var ok = new NativeInstallOutcome("Ok");
        Task<AppUpdateResult> Verify(NativeInstallOutcome result, PythonSuccessor? successor) =>
            PythonNativeMaintenance.VerifyAsync(row, proof, result, _ => Task.FromResult(successor));
        var success = await Verify(ok, next);
        Assert.True(success.VerifiedUpdated);
        Assert.Equal(proof, success.PythonCompletion!.Proof);
        Assert.Equal(next.Registration, success.PythonCompletion.Successor);
        Assert.Null(success.Installation);
        Assert.Equal("Ok", success.NativeStatus);
        Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted, success.CompletionEvidence);
        foreach (var failure in new[] { ok with { Status = "InstallError" }, ok with { HResult = -1 },
            ok with { InstallerCode = 1603 }, ok with { RebootRequired = true } })
            Assert.False((await Verify(failure, next)).VerifiedUpdated);
        foreach (var invalid in new PythonSuccessor?[] { null,
            next with { Installation = files with { Product = proof.Original } },
            next with { Installation = files with { Family = Guid.NewGuid() } },
            next with { Installation = files with { Layout = new string('D', 64) } },
            next with { Registration = original } })
        {
            var failed = await Verify(ok, invalid);
            Assert.False(failed.VerifiedUpdated);
            Assert.Null(failed.PythonCompletion);
        }
        var unavailable = await PythonNativeMaintenance.VerifyAsync(row, proof, ok, _ => throw new IOException());
        Assert.False(unavailable.VerifiedUpdated);
        Assert.Equal("VerificationFailed", unavailable.Status);
    }

    private const string InstallerManifest = """
        PackageIdentifier: Python.Python.3.15
        PackageVersion: 3.15.9
        Installers:
        - Architecture: x64
          InstallerType: burn
          Scope: machine
          InstallerUrl: https://www.python.org/ftp/python/3.15.9/python-3.15.9-amd64.exe
          InstallerSha256: 8A9B0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789AB
          UpgradeBehavior: install
          ProductCode: '{658CCEDB-BB37-48A9-A158-DFB3A3331002}'
          AppsAndFeaturesEntries:
          - DisplayVersion: 3.15.9150.0
            UpgradeCode: '{658CCEDB-BB37-48A9-A158-DFB3A3331003}'
          ElevationRequirement: elevatesSelf
        ManifestType: installer
        ManifestVersion: 1.28.0
        """;

    [Fact]
    public void NativeMaintenanceNeedsTheSameVerifiedBundleInBothScopesAndTheCorrectLine()
    {
        var machine = InstallerManifest.ReplaceLineEndings("\n").Replace("3.15.", "3.14.").Replace("3.15\n", "3.14\n");
        var user = machine[machine.IndexOf("- Architecture:", StringComparison.Ordinal)..machine.IndexOf("ManifestType:", StringComparison.Ordinal)]
            .Replace("Scope: machine", "Scope: user").Replace("  ElevationRequirement: elevatesSelf\n", "");
        var both = machine.Replace("Installers:\n", "Installers:\n" + user);
        var family = Guid.Parse(Family);
        var release = PythonSetupManifest.ReadWinGet(both, "3.14.9", family, [NewId]);
        Assert.Equal(new PythonSetupManifest(Guid.Parse(NewId), Digest), release);
        Assert.Null(PythonSetupManifest.Read(both, "3.14.9", family, [NewId]));
        Assert.Null(PythonSetupManifest.ReadWinGet(both, "3.15.9", family, [NewId]));
        Assert.Null(PythonSetupManifest.ReadWinGet(both, "3.14.9", family, [OldId]));
        Assert.Null(PythonSetupManifest.ReadWinGet(both, "3.14.9", Guid.NewGuid(), [NewId]));
        foreach (var bad in new[] { machine, both.Replace(user, user + user),
            both.Replace(user, user.Replace(NewId, OldId)), both.Replace(user, user.Replace(Digest, new string('F', 64))),
            both.Replace(user, user.Replace("python.org", "example.org")),
            both.Replace(user, user.Replace("Scope: user", "Scope: machine")),
            both.Replace(user, user.Replace("burn", "exe")), both.Replace(user, user.Replace("3.14.9150.0", "3.14.8150.0")) })
            Assert.Null(PythonSetupManifest.ReadWinGet(bad, "3.14.9", family, [NewId]));
    }

    [Fact]
    public void NativePathCanFollowOneKnownPythonButCannotChangeDefaultOrMixRoots()
    {
        const string root = @"C:\Fixture\B";
        const string first = @"C:\Fixture\A";
        var path = $@"{first}\Scripts\;{first}\;{root}\Scripts\;{root}\;C:\Windows";
        Assert.True(PythonInstallationReader.SafePath(root, path, true, first));
        Assert.False(PythonInstallationReader.SafePath(root, path, true));
        Assert.False(PythonInstallationReader.SafePath(root, path, true, @"C:\Another"));
        Assert.False(PythonInstallationReader.SafePath(root, path + ";" + root, true, first));
        Assert.False(PythonInstallationReader.SafePath(root, path + ";" + first, true, first));
        Assert.False(PythonInstallationReader.SafePath(root, path, false, first));
        Assert.False(PythonInstallationReader.SafePath(root, path.Replace(@"B\Scripts", @"C\Scripts"), true, first));
    }

    [Fact]
    public void OnlyOneCorroboratedInstallerForTheExistingFamilyIsUsable()
    {
        var manifest = InstallerManifest;
        var family = Guid.Parse(Family);
        var release = PythonSetupManifest.Read(manifest, NewVersion, family, [OldId, NewId]);
        Assert.NotNull(release);
        Assert.Equal(Guid.Parse(NewId), release.Product);
        Assert.Equal(Digest, release.Sha256);
        Assert.Equal("https://www.python.org/ftp/python/3.15.9/python-3.15.9-amd64.exe",
            PythonSetupPolicy.Installer(NewVersion).AbsoluteUri);
        Assert.Null(PythonSetupManifest.Read(manifest, "3.15.8", family, [NewId]));
        Assert.Null(PythonSetupManifest.Read(manifest, NewVersion, family, [OldId]));
        Assert.Null(PythonSetupManifest.Read(manifest, NewVersion, Guid.Parse(OldId), [NewId]));
        Assert.Null(PythonSetupManifest.Read(manifest, NewVersion, family, [NewId, NewId]));
        var entry = manifest[manifest.IndexOf("- Architecture", StringComparison.Ordinal)..manifest.IndexOf("ManifestType", StringComparison.Ordinal)];
        foreach (var bad in new[] { manifest.Replace(entry, entry + entry), manifest + "\n---\n{}", manifest.Replace("x64", "arm64"),
            manifest.Replace("machine", "user"), manifest.Replace("burn", "exe"), manifest.Replace("3.15.9150", "3.15.2150"),
            manifest.Replace("www.python.org", "www.python.org.example.invalid"), manifest.Replace("-amd64", ""),
            manifest.Replace(Digest, "0"), manifest.Replace(Family, OldId), manifest.Replace("elevatesSelf", "elevationRequired"),
            manifest.Replace("InstallerType:", "InstallerType: bad\n  InstallerType:"), manifest.Replace("PackageVersion:", "Channel: dev\nPackageVersion:"),
            manifest.Replace("UpgradeBehavior: install", "UpgradeBehavior: uninstallPrevious"), manifest.Replace("Python.Python", "Other.Product"),
            manifest.Replace("ManifestType: installer", "ManifestType: defaultLocale"), manifest.Replace("3.15.9/python-", "3.15.8/python-") })
            Assert.Null(PythonSetupManifest.Read(bad, NewVersion, family, [NewId]));
    }

    [Theory]
    [InlineData("3.14.9")]
    [InlineData("3.15.9/../")]
    [InlineData("3.15.8.1")]
    [InlineData("3.15.8rc1")]
    [InlineData("3.15.08")]
    [InlineData("3.15.66")]
    [InlineData("3.15.7\n")]
    public void RejectsNoncanonicalTargetsBeforeConstructingADownload(string version)
    {
        Assert.Throws<ArgumentException>(() => PythonSetupPolicy.Installer(version));
        Assert.Null(PythonSetupManifest.Read(InstallerManifest, version, new(Family), [NewId]));
    }

    [Fact]
    public void OnlyTheBoundLocalRecordAndAnUnclaimedCatalogLineQualify()
    {
        var app = Registration();
        var match = new InstalledCopySnapshot(app.CatalogPackageId!, app.InstalledVersion!, "", "user", "exe", [OldId], []);
        var remote = new InstalledCopySnapshot("Python.Python.3.15", "", "", "unknown", "unknown", [], []);
        Assert.True(PythonSetupSource.ExactLocal(app, new([match])));
        Assert.True(PythonSetupSource.Unclaimed(new([remote])));
        Assert.False(PythonSetupSource.Unclaimed(new([remote with { Version = "3.15.7" }])));
        Assert.False(PythonSetupSource.Unclaimed(new([remote with { PackageId = "Python.Python.3.14" }])));
        Assert.False(PythonSetupSource.Unclaimed(new([remote, remote])));
        Assert.False(PythonSetupSource.Unclaimed(new([remote], true)));
        Assert.False(PythonSetupSource.ExactLocal(app, new([match], true)));
        Assert.False(PythonSetupSource.ExactLocal(app, new([match, match])));
        foreach (var old in new[] { match with { PackageId = "Python.Python.3.15" }, match with { Scope = "machine" },
            match with { InstallerType = "msix" }, match with { Version = "3.15.8150.0" }, match with { ProductCodes = [OldId, NewId] },
            match with { ProductCodes = [NewId] }, match with { Channel = "dev" }, match with { PackageFamilyNames = ["Another"] } })
            Assert.False(PythonSetupSource.ExactLocal(app, new([old])));
    }

    [Fact]
    public void BundleHeaderMustNameTheReviewedProductAndSupportedFormat()
    {
        var bytes = new byte[24];
        new byte[] { 0, 0x43, 0xf1, 0, 2, 0, 0, 0 }.CopyTo(bytes, 0);
        Guid.Parse(OldId).ToByteArray().CopyTo(bytes, 8);
        Assert.True(PythonInstallationReader.MatchesHeader(bytes, new Guid(OldId)));
        Assert.False(PythonInstallationReader.MatchesHeader(bytes, new Guid(NewId)));
        Assert.False(PythonInstallationReader.MatchesHeader(bytes.AsSpan(0, 23), new Guid(OldId)));
        bytes[4] = 1;
        Assert.False(PythonInstallationReader.MatchesHeader(bytes, new Guid(OldId)));
        bytes[4] = 2;
        bytes[0] = 1;
        Assert.False(PythonInstallationReader.MatchesHeader(bytes, new Guid(OldId)));
    }

    [Fact]
    public void AvoidMovingAnInterpreterAheadOfAnotherAppOnPath()
    {
        string root = @"C:\Sample runtime";
        var first = @"C:\Sample runtime\Scripts\;c:\sample runtime\;C:\Other\";
        Assert.True(PythonInstallationReader.SafePath(root, first, true));
        Assert.True(PythonInstallationReader.SafePath(root, @"C:\Other\", false));
        Assert.False(PythonInstallationReader.SafePath(root, first, false));
        Assert.False(PythonInstallationReader.SafePath(root, @"C:\Other\;" + first, true));
        Assert.False(PythonInstallationReader.SafePath(root, first + ";" + root, true));
        Assert.False(PythonInstallationReader.SafePath(root, root, true));
        Assert.False(PythonInstallationReader.SafePath(root, root, false));
    }

    [Theory]
    [InlineData("Python 3.15.7 Core Interpreter (64-bit)", "core")]
    [InlineData("Python 3.15.7 Standard Library (64-bit)", "lib")]
    [InlineData("Python 3.15.7 Executables (64-bit)", "exe")]
    [InlineData("Python 3.15.7 pip Bootstrap (64-bit)", "pip")]
    [InlineData("Python 3.15.7 (64-bit)", null)]
    [InlineData("Python 3.15.8 Standard Library (64-bit)", null)]
    [InlineData("Python 3.15.7 Not a component (64-bit)", null)]
    [InlineData("Python 3.15.7 Standard Library (32-bit)", null)]
    public void DistinguishesMatchingPartsFromOtherRuntimeInstallations(string display, string? part)
        => Assert.Equal(part, PythonInstallationReader.Component(display, "3.15.7"));

    private sealed class TestInstaller : IPythonSetupInstaller
    {
        public int Starts { get; private set; }
        public Task<AppUpdateResult> RunAsync(AppUpdateReview review, IProgress<AppUpdateProgress> progress, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Starts++;
            progress.Report(new(AppUpdatePhase.Installing));
            return Task.FromResult(new AppUpdateResult(true, "Updated", "Ok", InstallerCode: 0));
        }
    }

    private sealed class Harness : IDisposable
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("Upr-python-");
        public string Storage => Path.Combine(folder.FullName, "downloads");
        public TestInstaller Installer { get; } = new();
        public FileUpdateAttemptJournal Journal { get; }
        public AppUpdateBackendRouter Router { get; }
        public AppUpdateCoordinator Flow { get; }

        public Harness(IPythonSetupSource source)
        {
            Journal = new(Path.Combine(folder.FullName, "journal"));
            var backend = new PythonSetupBackend(source, Installer, new UpdateAttemptCoordinator(Journal));
            Router = new([new(PythonSetupPolicy.Adapter, PythonSetupPolicy.Source, backend)]);
            Flow = new(Router);
        }

        public void Dispose() => folder.Delete(recursive: true);
    }

    [Fact]
    public async Task IndividualReviewRechecksIdentityAndUsesTheExistingAttemptJournalOnce()
    {
        var row = await Scan(Proof);
        using var harness = new Harness(new Probe(Proof));
        var review = await harness.Flow.PrepareAsync(row, null, default);
        Assert.Equal(Publisher, review.Publisher);
        Assert.True(review.RequiresAdministratorApproval);
        Assert.Equal(0, harness.Installer.Starts);
        var result = await harness.Flow.ConfirmAsync(review, review.Fingerprint, new Progress<AppUpdateProgress>(), default);
        Assert.True(result.VerifiedUpdated, result.Message);
        Assert.NotNull(result.AttemptId);
        Assert.False(result.ReconciliationRequired);
        Assert.Equal(UpdateJournalState.Clear, (await harness.Journal.ReadAsync(default)).State);
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Flow.ConfirmAsync(review, review.Fingerprint,
            new Progress<AppUpdateProgress>(), default));
        Assert.Equal(1, harness.Installer.Starts);
    }

    [Fact]
    public async Task DeclinedReviewDuplicateQueueAndChangedFilesNeverReachTheInstaller()
    {
        var row = await Scan(Proof);
        using var harness = new Harness(new Probe(Proof));
        var batch = await new BatchUpdateCoordinator(harness.Router).PrepareAsync([row], default);
        Assert.Null(Assert.Single(batch.Items).Review);
        var review = await harness.Flow.PrepareAsync(row, null, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Flow.ConfirmAsync(review, "wrong",
            new Progress<AppUpdateProgress>(), default));
        var direct = await harness.Router.PrepareAsync(row, null, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Router.ApplyAsync(direct with { InstallerSignature = Digest },
            new Progress<AppUpdateProgress>(), default));
        var cancelled = await harness.Flow.ConfirmAsync(review, review.Fingerprint, new Progress<AppUpdateProgress>(), new CancellationToken(true));
        Assert.Equal(UpdateCompletionEvidence.NoMutation, cancelled.CompletionEvidence);
        Assert.Equal(0, harness.Installer.Starts);
        foreach (var change in new[] { Proof with { Layout = new string('D', 64) }, Proof with { Sha256 = new string('F', 64) },
            Proof with { Registration = new string('E', 64) }, Proof with { Family = Guid.NewGuid() }, null })
        {
            using var other = new Harness(new Probe(change));
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => other.Flow.PrepareAsync(row, null, default));
            Assert.Equal(0, other.Installer.Starts);
        }
    }

    private sealed class InstallerFeed(byte[] content, HttpStatusCode status = HttpStatusCode.OK,
        bool redirect = false, int? length = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Equal("https://www.python.org/ftp/python/3.15.9/python-3.15.9-amd64.exe", request.RequestUri?.AbsoluteUri);
            var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(content), RequestMessage = request };
            if (redirect) response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://example.invalid/another.exe");
            if (length is not null) response.Content.Headers.ContentLength = length;
            return Task.FromResult(response);
        }
    }

    private static readonly byte[] Fixture = "fixture content, not an executable"u8.ToArray();
    private static PythonSetupProof Download => Proof with { Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Fixture)) };

    [Fact]
    public async Task KeepsOnlyItsOwnLockedSettingsAndExactPayloadButRefusesUnsignedBytes()
    {
        using var harness = new Harness(new Probe(null));
        using var client = new HttpClient(new InstallerFeed(Fixture));
        string path;
        using (var stage = new PythonSetupStage(harness.Storage, NewVersion))
        {
            await stage.FetchAsync(client, Download, new Progress<AppUpdateProgress>(), default);
            path = stage.Executable;
            Assert.Equal("python-3.15.9-amd64.exe", Path.GetFileName(path));
            Assert.Equal(Fixture, File.ReadAllBytes(path));
            Assert.Throws<IOException>(() => File.WriteAllText(path, "replacement"));
            var config = Path.Combine(Path.GetDirectoryName(path)!, "unattend.xml");
            Assert.Equal("<Options/>", File.ReadAllText(config));
            Assert.Throws<IOException>(() => File.WriteAllText(config, "unexpected"));
            Assert.Throws<InvalidOperationException>(() => stage.Verify(Download));
        }
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFileSystemEntries(harness.Storage));
    }

    [Theory]
    [InlineData("redirect")]
    [InlineData("moved")]
    [InlineData("wrongDigest")]
    [InlineData("truncated")]
    [InlineData("oversize")]
    [InlineData("extraBytes")]
    public async Task RejectsAChangedOrIncompleteInstallerBeforeVerification(string issue)
    {
        using var harness = new Harness(new Probe(null));
        using var client = new HttpClient(new InstallerFeed(Fixture,
            issue == "moved" ? HttpStatusCode.Redirect : HttpStatusCode.OK, issue == "redirect",
            issue switch { "truncated" => Fixture.Length + 1, "extraBytes" => Fixture.Length - 1, "oversize" => int.MaxValue, _ => null }));
        using (var stage = new PythonSetupStage(harness.Storage, NewVersion))
            await Assert.ThrowsAsync<InvalidDataException>(() => stage.FetchAsync(client, issue == "wrongDigest" ? Proof : Download,
                new Progress<AppUpdateProgress>(), default));
        Assert.Empty(Directory.GetFileSystemEntries(harness.Storage));
    }

    [Fact]
    public async Task CancellationCleansOnlyItsOwnFilesAndLeavesForeignContentAlone()
    {
        using var harness = new Harness(new Probe(null));
        using var client = new HttpClient(new InstallerFeed(Fixture));
        using (var stage = new PythonSetupStage(harness.Storage, NewVersion))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stage.FetchAsync(client, Download,
                new Progress<AppUpdateProgress>(), new CancellationToken(true)));
        Assert.Empty(Directory.GetFileSystemEntries(harness.Storage));
        string sibling;
        using (var stage = new PythonSetupStage(harness.Storage, NewVersion))
        {
            await stage.FetchAsync(client, Download, new Progress<AppUpdateProgress>(), default);
            sibling = Path.Combine(Path.GetDirectoryName(stage.Executable)!, "other.data");
            File.WriteAllText(sibling, "other file");
            Assert.Throws<InvalidOperationException>(() => stage.Verify(Download));
        }
        Assert.Equal("other file", File.ReadAllText(sibling));
    }

    private static PythonSuccessor Successor()
    {
        var original = Proof;
        return new(new PythonInstallation(original.Product, original.Family, original.Layout, new string('F', 64),
            @"C:\Synthetic"), Registration(NewId, NewVersion, "3.15.9150.0"));
    }

    [Fact]
    public async Task DelayedNewRegistrationReplacesOnlyTheConfirmedInstallationWithoutAScan()
    {
        var row = await Scan(Proof);
        var after = Successor();
        int checks = 0;
        var result = await PythonSetupInstaller.VerifyAsync(row, 0,
            _ => Task.FromResult(++checks == 1 ? null : after));
        Assert.True(result.VerifiedUpdated);
        Assert.Equal(2, checks);
        Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted, result.CompletionEvidence);
        var item = new BatchItemOutcome(row, BatchItemDisposition.Updated, result.Message, result) { ConfirmedRow = row };
        var projected = CompletedInstallation.Project(item, row);
        Assert.NotNull(projected);
        Assert.Equal(NewId, projected.Installed.ProductCode);
        Assert.Equal("3.15.9", RowPresentation.InstalledVersion(projected));
        Assert.Equal(AppStatus.NoNewerCatalogVersion, projected.Status);
        Assert.False(AppUpdateEligibility.CanReview(projected, DateTimeOffset.UtcNow));
        Assert.Null(projected.Catalog.PythonSetup);
        Assert.Null(CompletedInstallation.Project(item, row with { Installed = row.Installed with { ProductCode = NewId } }));
        Assert.Null(CompletedInstallation.Project(item, row with { Catalog = row.Catalog with { PythonSetup = null } }));
        Assert.Null(CompletedInstallation.Project(item with { NativeResult = result with { ReconciliationRequired = true } }, row));
    }

    [Fact]
    public void WrongFamilyPathEditionOrRegistrationNeverCountsAsACompletedUpdate()
    {
        var after = Successor();
        Assert.True(PythonSetupInstaller.Matches(Proof, after));
        var binary = after.Installation;
        foreach (var wrong in new[] { after with { Installation = binary with { Family = Guid.NewGuid() } },
            after with { Installation = binary with { Product = Guid.Parse(OldId) } },
            after with { Installation = binary with { Layout = new string('C', 64) } },
            after with { Registration = Registration() }, after with { Registration = after.Registration with { Name = "Python 3.15.9 (32-bit)" } },
            after with { Registration = Registration(NewId, "3.15.8", "3.15.8150.0") },
            after with { Registration = after.Registration with { IdentityEvidenceIncomplete = true } } })
            Assert.False(PythonSetupInstaller.Matches(Proof, wrong));
    }

    [Theory]
    [InlineData(3010, BatchItemDisposition.RestartRequired)]
    [InlineData(1641, BatchItemDisposition.RestartRequired)]
    [InlineData(1602, BatchItemDisposition.Cancelled)]
    [InlineData(1223, BatchItemDisposition.Cancelled)]
    [InlineData(unchecked((int)0x800704C7), BatchItemDisposition.Cancelled)]
    [InlineData(1603, BatchItemDisposition.Failed)]
    public async Task InstallerOutcomesCannotBeMisreportedAsSuccess(int code, BatchItemDisposition expected)
    {
        var row = await Scan(Proof);
        var result = await PythonSetupInstaller.VerifyAsync(row, unchecked((uint)code), _ => throw new InvalidOperationException());
        Assert.False(result.VerifiedUpdated);
        Assert.Equal(expected, BatchItemOutcome.Classify(result));
        Assert.Equal(UpdateCompletionEvidence.NativeOperationCompleted, result.CompletionEvidence);
    }

    [Fact]
    public void RestartManagerRecognizesFilesInUseAndDoesNotCloseAnything()
    {
        Assert.Throws<InvalidOperationException>(() => PythonUseCheck.Idle([]));
        var running = Environment.ProcessPath!;
        Assert.False(PythonUseCheck.Idle([running]));
        Assert.True(File.Exists(running));
        using var test = new Harness(new Probe(null));
        Directory.CreateDirectory(test.Storage);
        var unused = Path.Combine(test.Storage, "unused.data");
        File.WriteAllText(unused, "fixture");
        Assert.True(PythonUseCheck.Idle([unused]));
    }

    [Fact]
    public async Task WindowsInstallerRejectsAlteredOrCanceledReviewsBeforeOpeningTheNetwork()
    {
        var row = await Scan(Proof);
        var source = new Probe(Proof);
        using var harness = new Harness(source);
        var review = await harness.Flow.PrepareAsync(row, null, default);
        var installer = new PythonSetupInstaller(harness.Storage, source);
        var progress = new Progress<AppUpdateProgress>();
        foreach (var result in new[] {
            await installer.RunAsync(review, progress, new CancellationToken(true)),
            await installer.RunAsync(review with { InstallerSignature = "" }, progress, default),
            await installer.RunAsync(review with { RequiresAdministratorApproval = false }, progress, default) })
        {
            Assert.Equal(UpdateCompletionEvidence.NoMutation, result.CompletionEvidence);
            Assert.False(result.VerifiedUpdated);
        }
        Assert.False(Directory.Exists(harness.Storage));
    }

    [Fact]
    public async Task ConfirmationAndDetailsDescribeThePublisherRouteAndMachineScope()
    {
        var row = await Scan(Proof);
        using var harness = new Harness(new Probe(Proof));
        var review = await harness.Flow.PrepareAsync(row, null, default);
        var details = RowPresentation.ReviewDetails(review);
        Assert.Contains("python.org", details);
        Assert.Contains("all users", details, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("64-bit", details);
        Assert.DoesNotContain("unspecified", details);
        Assert.DoesNotContain("Installed scope: user", details);
        Assert.Contains("Python Setup", RowDetailsFormatter.NextStep(row, DateTimeOffset.UtcNow));
        Assert.Contains("individually", RowPresentation.AutomaticUpdateReason(row, DateTimeOffset.UtcNow));
    }
}
