// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Settings;
using Denice.TestHelpers;
using Denice.Tests.Shared;
using Denice.Updates;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Finding and installing a newer Denice from GitHub Releases: the off switch, a check at every start, the channel, the
/// version order, this platform's release file, its <c>.zip.sha256</c>, what is recorded as the last check, and the
/// checks a long-running session makes every interval (<see cref="UpdateLoop"/>), and the long-running host that runs a
/// command alongside them and restarts into a ready newer version (<see cref="LongRunningHost"/>, D6). GitHub
/// is a fake handler (no network), the disk is simulated, the clock is fake, and the cosign check is stood in for; the
/// installer's own checks are proven in <see cref="VersionInstallerTests"/>.
/// </summary>
public sealed class UpdateServiceTests : IDisposable
{
    private const string Running = "0.1.200-pre-release+bbbbbbb";
    private const string Rid = "osx-arm64";
    private const string Downloads = "https://github.test/download/";
    private const string Entry = "denice-v" + Running + "-" + Rid;

    private static readonly DateTimeOffset Start = new(2026, 11, 16, 9, 30, 0, TimeSpan.Zero);

    private readonly FakeGitHub github = new();
    private readonly FakeTimeProvider clock = new(Start);
    private readonly RecordingConsole console = new();
    private readonly List<object> releases = [];
    private readonly Channel<TimeSpan> waits = Channel.CreateUnbounded<TimeSpan>();
    private string root = null!;
    private string versionDirectory = null!;
    private UpdateService? service;

    private static ReleaseTrust AcceptingCosign { get; } =
        new((_, _, _, _) => Task.FromResult<string?>(null), DeniceSigningCertificates.Sha256Fingerprints.ToArray());

    private UpdateService Service => service ??= new UpdateService(github, AcceptingCosign);

    [Theory]
    [InlineData(UpdateRequest.AtStart)]
    [InlineData(UpdateRequest.WhileRunning)]
    public async Task WhenUpdatesAreSwitchedOff_NothingIsChecked(UpdateRequest request)
    {
        using TestLayer t = Begin();
        t.Settings(s => s.Override(UpdateSettings.Enabled, false));

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(request, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.Disabled);
        github.Requests.Should().BeEmpty();
        LastCheck().Should().BeNull();
    }

    [Fact]
    public async Task AManualCheck_OverridesTheOffSwitch()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        t.Settings(s => s.Override(UpdateSettings.Enabled, false));
        RecordLastCheck(Start - TimeSpan.FromMinutes(1));
        AddRelease(version, prerelease: true, zip: TestReleases.Release(version, TestReleases.Files(version)));
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.Manual, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.Installed(version));
    }

    [Fact]
    public async Task ANewerVersionTheLoaderMarkedBad_IsNotOfferedAgain()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        string folder = Path.Combine(root, LoaderProtocol.VersionsDirectory, version);
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(folder);
        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(folder, LoaderProtocol.BadMarker), string.Empty);
        AddRelease(version, prerelease: true, zip: TestReleases.Release(version, TestReleases.Files(version)));
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.WhileRunning, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.NoNewerVersion);
    }

    [Fact]
    public async Task WithoutALoader_ThereIsNothingToUpdate()
    {
        using TestLayer t = Begin(loader: false, entry: null);
        var developerRun = new UpdateService(github, AcceptingCosign);
        using (developerRun)
        {
            UpdateOutcome outcome = await developerRun.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

            outcome.Should().Be(UpdateOutcome.NotInstalledByLoader);
        }

        github.Requests.Should().BeEmpty();
    }

    // Tim: "it should fix to it's version so it's not fighting the debuger": a local build (eng/devsetup.sh run) never
    // checks for updates, even when asked to now.
    [Theory]
    [InlineData(UpdateRequest.AtStart)]
    [InlineData(UpdateRequest.WhileRunning)]
    [InlineData(UpdateRequest.Manual)]
    public async Task ALocalBuild_NeverChecksForUpdates(UpdateRequest request)
    {
        using TestLayer t = Begin(running: "0.1.300-local+ccccccc");
        AddRelease("0.1.900-pre-release+ddddddd", prerelease: true);
        ServeReleases();
        var localBuild = new UpdateService(github, AcceptingCosign);
        using (localBuild)
        {
            UpdateOutcome outcome = await localBuild.CheckAndInstallAsync(request, null, CancellationToken.None);

            outcome.Should().Be(UpdateOutcome.LocalBuild);
        }

        github.Requests.Should().BeEmpty();
    }

    // Tim: "Check at every start" — the last check never holds a start check back, however recent (or even in the future).
    [Theory]
    [InlineData(UpdateRequest.AtStart, -1)]
    [InlineData(UpdateRequest.AtStart, -300)]
    [InlineData(UpdateRequest.AtStart, -420)]
    [InlineData(UpdateRequest.AtStart, 1440)]
    [InlineData(UpdateRequest.WhileRunning, -1)]
    [InlineData(UpdateRequest.Manual, -1)]
    public async Task EveryCheck_RunsWhateverTheLastCheck_AndRecordsIt(UpdateRequest request, int lastCheckMinutesFromNow)
    {
        using TestLayer t = Begin();
        RecordLastCheck(Start + TimeSpan.FromMinutes(lastCheckMinutesFromNow));
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(request, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.NoNewerVersion);
        ListReads().Should().ContainSingle();
        LastCheck().Should().Be(Start);
    }

    [Fact]
    public async Task AnUnreadableLastCheck_CountsAsNoCheck()
    {
        using TestLayer t = Begin();
        LastUpdateCheck.Record(Start);
        ServiceLookup.Get<IFileWriter>().WriteAllText(new LastUpdateCheck().FilePath, "yesterday");
        ServeReleases();

        (await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None)).Should().Be(UpdateOutcome.NoNewerVersion);
    }

    [Fact]
    public void TheLastCheck_IsOneTimeInItsOwnFileBesideTheSettings()
    {
        using TestLayer t = Begin();
        var lastCheck = new LastUpdateCheck();
        LastUpdateCheck.Record(Start);

        Path.GetDirectoryName(lastCheck.FilePath).Should().Be(ServiceLookup.Get<IUserDataFolder>().Path);
        Path.GetFileName(lastCheck.FilePath).Should().Be("last-update-check.txt");
        ServiceLookup.Get<IFileReader>().ReadAllText(lastCheck.FilePath).Should().Be("2026-11-16T09:30:00.0000000+00:00\n");
        ServiceLookup.Get<ISettingsCatalog>().All.Select(setting => setting.Name).Should().NotContain(name => name.Contains("last", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheStableChannel_IgnoresPreReleases()
    {
        using TestLayer t = Begin();
        t.Settings(s => s.Override(UpdateSettings.Channel, UpdateChannel.Stable));
        AddRelease("0.1.300+ccccccc", prerelease: false);
        AddRelease("0.1.400-pre-release+ddddddd", prerelease: true);
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.Installed("0.1.300+ccccccc"));
        Installed("0.1.300+ccccccc").Should().BeTrue();
        github.WasRequested(ZipUrl("0.1.400-pre-release+ddddddd")).Should().BeFalse();
    }

    [Theory]
    [InlineData("0.1.300+ccccccc", "0.1.400-pre-release+ddddddd", "0.1.400-pre-release+ddddddd")]
    [InlineData("0.1.500+ccccccc", "0.1.400-pre-release+ddddddd", "0.1.500+ccccccc")]
    [InlineData("0.1.300+ccccccc", "0.1.300-pre-release+ddddddd", "0.1.300+ccccccc")]
    public async Task ThePreReleaseChannel_TakesTheHighestOfReleasesAndPreReleases(string release, string preRelease, string expected)
    {
        using TestLayer t = Begin();
        t.Settings(s => s.Override(UpdateSettings.Channel, UpdateChannel.PreRelease));
        AddRelease(release, prerelease: false);
        AddRelease(preRelease, prerelease: true);
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.Installed(expected));
        Installed(expected).Should().BeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(UpdateChannel.PreRelease)]
    [InlineData(UpdateChannel.Stable)]
    public async Task EveryChannelButInternal_NeverOffersAnInternalBuild(UpdateChannel? channel)
    {
        using TestLayer t = Begin();
        t.Settings(s => _ = channel is { } chosen ? s.Override(UpdateSettings.Channel, chosen) : s.PassThrough(UpdateSettings.Channel));

        AddRelease("0.1.300+ccccccc", prerelease: false);
        AddRelease("0.1.900-internal+eeeeeee", prerelease: true);
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.Installed("0.1.300+ccccccc"));
        github.WasRequested(ZipUrl("0.1.900-internal+eeeeeee")).Should().BeFalse();
    }

    [Theory]
    [InlineData("0.1.900-internal+eeeeeee", "0.1.400-pre-release+ddddddd", "0.1.300+ccccccc", "0.1.900-internal+eeeeeee")]
    [InlineData("0.1.200-internal+eeeeeee", "0.1.400-pre-release+ddddddd", "0.1.300+ccccccc", "0.1.400-pre-release+ddddddd")]
    [InlineData("0.1.200-internal+eeeeeee", "0.1.100-pre-release+ddddddd", "0.1.300+ccccccc", "0.1.300+ccccccc")]
    public async Task TheInternalChannel_TakesTheHighestOfInternalPreReleaseAndStable(
        string internalBuild, string preRelease, string stable, string expected)
    {
        using TestLayer t = Begin();
        t.Settings(s => s.Override(UpdateSettings.Channel, UpdateChannel.Internal));
        AddRelease(stable, prerelease: false);
        AddRelease(preRelease, prerelease: true);
        AddRelease(internalBuild, prerelease: true);
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.Installed(expected));
    }

    [Fact]
    public void TheDefaultChannel_IsStable()
    {
        using TestLayer t = Begin();
        t.Settings(s => s.PassThrough(UpdateSettings.Channel));

        ServiceLookup.Get<ISettings>().Read(UpdateSettings.Channel).Should().Be(UpdateChannel.Stable);
        UpdateSettings.Channel.DefaultText.Should().Be("stable");
    }

    [Fact]
    public async Task TheDefaultChannel_WithOnlyPreReleases_OffersNothing()
    {
        using TestLayer t = Begin();
        t.Settings(s => s.PassThrough(UpdateSettings.Channel));
        AddRelease("0.1.900+eeeeeee", prerelease: false, draft: true);
        AddRelease("0.1.300-pre-release+ccccccc", prerelease: true);
        AddRelease("0.1.400-pre-release+ddddddd", prerelease: true);
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.NoNewerVersion, "the default is stable, and a draft is not a stable release");
        github.WasRequested(ZipUrl("0.1.400-pre-release+ddddddd")).Should().BeFalse();
    }

    [Theory]
    [InlineData("0.1.300+ccccccc", "0.1.300+ccccccc")]
    [InlineData("0.1.100+ccccccc", null)]
    public async Task TheDefaultChannel_FollowsStableOnly(string stable, string? expected)
    {
        using TestLayer t = Begin();
        t.Settings(s => s.PassThrough(UpdateSettings.Channel));
        AddRelease(stable, prerelease: false);
        AddRelease("0.1.400-pre-release+ddddddd", prerelease: true);
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Should().Be(expected is null ? UpdateOutcome.NoNewerVersion : UpdateOutcome.Installed(expected));
        github.WasRequested(ZipUrl("0.1.400-pre-release+ddddddd")).Should().BeFalse();
    }

    [Fact]
    public async Task OfTwoBuildsOfOneVersion_TheBuildHashBreaksTheTie()
    {
        using TestLayer t = Begin();
        AddRelease("0.1.300-pre-release+aaaaaaa", prerelease: true);
        AddRelease("0.1.300-pre-release+fffffff", prerelease: true);
        AddRelease("0.1.300-pre-release+ccccccc", prerelease: true);
        ServeReleases();

        (await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None))
            .Should().Be(UpdateOutcome.Installed("0.1.300-pre-release+fffffff"));
    }

    [Fact]
    public async Task Drafts_AreSkipped()
    {
        using TestLayer t = Begin();
        AddRelease("0.1.900-pre-release+eeeeeee", prerelease: true, draft: true);
        AddRelease("0.1.300-pre-release+ccccccc", prerelease: true);
        ServeReleases();

        (await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None))
            .Should().Be(UpdateOutcome.Installed("0.1.300-pre-release+ccccccc"));
        github.WasRequested(ZipUrl("0.1.900-pre-release+eeeeeee")).Should().BeFalse();
    }

    [Theory]
    [InlineData(Running)]
    [InlineData("0.1.200-pre-release+aaaaaaa")]
    [InlineData("0.1.100+fffffff")]
    public async Task WithNothingNewer_NothingIsDownloadedAndTheCheckIsRecorded(string highest)
    {
        using TestLayer t = Begin();
        AddRelease(highest, prerelease: true);
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.NoNewerVersion);
        github.Requests.Select(request => request.RequestUri!.AbsoluteUri).Should().Equal(
            UpdateService.ReleasesUrl.AbsoluteUri, UpdateService.ReleasesSignatureUrl.AbsoluteUri);
        LastCheck().Should().Be(Start);
    }

    [Fact]
    public async Task OnlyThisPlatformsReleaseFile_IsConsidered()
    {
        using TestLayer t = Begin();
        AddRelease("0.1.500-pre-release+eeeeeee", prerelease: true, rids: ["linux-x64", "win-x64"]);
        AddRelease("0.1.300-pre-release+ccccccc", prerelease: true, rids: ["linux-x64", Rid, "win-x64"]);
        ServeReleases();

        (await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None))
            .Should().Be(UpdateOutcome.Installed("0.1.300-pre-release+ccccccc"));
        github.Requests.Select(request => request.RequestUri!.AbsoluteUri)
            .Should().NotContain(url => url.Contains("linux", StringComparison.Ordinal) || url.Contains("win", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OnWindows_TheEntrysExeSuffixIsNotPartOfThePlatform()
    {
        using TestLayer t = Begin(entry: $"denice-v{Running}-win-x64.exe");
        using var windows = new UpdateService(github, AcceptingCosign);
        AddRelease("0.1.300-pre-release+ccccccc", prerelease: true, rids: [Rid, "win-x64"]);
        ServeReleases();

        await windows.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        github.WasRequested(ZipUrl("0.1.300-pre-release+ccccccc", "win-x64")).Should().BeTrue();
    }

    [Fact]
    public async Task AFileSharingTheEntrysPrefix_DoesNotNameThePlatform()
    {
        using TestLayer t = Begin(entry: $"denice-v{Running}-win-x64.exe");
        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(versionDirectory, $"denice-v{Running}-win-x64.pdb"), "debug");
        using var windows = new UpdateService(github, AcceptingCosign);
        AddRelease("0.1.300-pre-release+ccccccc", prerelease: true, rids: [Rid, "win-x64"]);
        ServeReleases();

        await windows.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        github.WasRequested(ZipUrl("0.1.300-pre-release+ccccccc", "win-x64")).Should().BeTrue();
    }

    [Fact]
    public async Task AVersionFolderWithOnlyADebugFileSharingTheEntrysPrefix_Fails()
    {
        using TestLayer t = Begin(entry: $"denice-v{Running}-win-x64.pdb");
        using var broken = new UpdateService(github, AcceptingCosign);
        ServeReleases();

        UpdateOutcome outcome = await broken.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Result.Should().Be(UpdateResult.Failed);
        outcome.Reason.Should().Contain("<rid> entry");
        github.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AVersionFolderWithoutItsEntry_Fails()
    {
        using TestLayer t = Begin(entry: "something-else");
        using var broken = new UpdateService(github, AcceptingCosign);
        ServeReleases();

        UpdateOutcome outcome = await broken.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Result.Should().Be(UpdateResult.Failed);
        outcome.Reason.Should().Contain("<rid> entry");
        github.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AReleaseWithoutItsZipSha256_FailsAndRecordsNothing()
    {
        using TestLayer t = Begin();
        AddRelease("0.1.300-pre-release+ccccccc", prerelease: true, withChecksum: false);
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Result.Should().Be(UpdateResult.Failed);
        outcome.Reason.Should().Contain("no .zip.sha256");
        NothingInstalledOrRecorded("0.1.300-pre-release+ccccccc");
    }

    [Fact]
    public async Task AZipThatDoesNotMatchItsSha256_FailsInstallsNothingAndRecordsNothing()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        AddRelease(version, prerelease: true);
        ServeReleases();
        github.Answer(ZipUrl(version) + ".sha256", $"{new string('0', 64)}  denice-v{version}-{Rid}.zip\n");

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Result.Should().Be(UpdateResult.Failed);
        outcome.Reason.Should().Contain("does not match its .zip.sha256");
        NothingInstalledOrRecorded(version);
    }

    [Fact]
    public async Task AReleaseTheInstallerRefuses_FailsAndRecordsNothing()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        using var refusing = new UpdateService(github, new ReleaseTrust(
            (signed, _, _, _) => Task.FromResult<string?>(IsReleaseList(signed) ? null : "not Denice's release workflow"), []));
        AddRelease(version, prerelease: true);
        ServeReleases();

        UpdateOutcome outcome = await refusing.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Result.Should().Be(UpdateResult.Failed);
        outcome.Reason.Should().Contain("not Denice's release workflow");
        NothingInstalledOrRecorded(version);
    }

    [Fact]
    public async Task AReleaseListNotSignedByDenice_IsNotUsed_AndNothingIsInstalledOrRecorded()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        using var refusing = new UpdateService(github, new ReleaseTrust(
            (signed, _, _, _) => Task.FromResult<string?>(IsReleaseList(signed) ? "not Denice's release workflow" : null),
            DeniceSigningCertificates.Sha256Fingerprints.ToArray()));
        AddRelease(version, prerelease: true);
        ServeReleases();

        UpdateOutcome outcome = await refusing.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Result.Should().Be(UpdateResult.Failed);
        outcome.Reason.Should().Contain("The release list was not used").And.Contain("not Denice's release workflow");
        NothingInstalledOrRecorded(version);
    }

    [Fact]
    public async Task AReleaseListWithoutItsSignature_IsNotUsed()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        AddRelease(version, prerelease: true);
        github.Answer(UpdateService.ReleasesUrl.AbsoluteUri, JsonSerializer.Serialize(releases));

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Result.Should().Be(UpdateResult.Failed);
        NothingInstalledOrRecorded(version);
    }

    [Fact]
    public void TheReleaseList_IsAReleaseDownload_NotGitHubsApi()
    {
        using TestLayer t = Begin();
        UpdateService.ReleasesUrl.Host.Should().Be("github.com");
        UpdateService.ReleasesSignatureUrl.AbsoluteUri.Should().Be(UpdateService.ReleasesUrl.AbsoluteUri + ".cosign.bundle");
    }

    [Fact]
    public async Task TheReleaseListHolder_IsNeverOfferedAsAVersion()
    {
        using TestLayer t = Begin();
        releases.Add(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["tag_name"] = "release-list",
            ["draft"] = false,
            ["prerelease"] = true,
            ["assets"] = new List<object>
            {
                Asset("releases.json", UpdateService.ReleasesUrl.AbsoluteUri, 100),
                Asset($"denice-vrelease-list-{Rid}.zip", "https://github.test/download/holder.zip", 1),
            },
        });
        ServeReleases();

        (await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None)).Result
            .Should().Be(UpdateResult.NoNewerVersion);
    }

    [Fact]
    public async Task ASuccessfulDownload_IsInstalledAndTheCheckRecorded()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        AddRelease(version, prerelease: true);
        ServeReleases();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.Installed(version));
        outcome.Version.Should().Be(version);
        Installed(version).Should().BeTrue();
        ServiceLookup.Get<IFileReader>()
            .ReadAllText(Path.Combine(root, LoaderProtocol.VersionsDirectory, version, "Denice.Runtime.dll")).Should().Be("runtime");
        LastCheck().Should().Be(Start);
    }

    [Fact]
    public async Task EveryRequest_NamesDeniceAndItsVersion_AndTheSignedListComesFirst()
    {
        using TestLayer t = Begin();
        AddRelease("0.1.300-pre-release+ccccccc", prerelease: true);
        ServeReleases();

        await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        github.Requests.Should().HaveCount(4).And.OnlyContain(request =>
            request.Method == HttpMethod.Get && request.Headers.UserAgent.ToString() == $"Denice/{Running}");
        github.Requests.Take(2).Select(request => request.RequestUri!.AbsoluteUri).Should().Equal(
            "https://github.com/denice-aios/denice/releases/download/release-list/releases.json",
            "https://github.com/denice-aios/denice/releases/download/release-list/releases.json.cosign.bundle");
        github.Requests.Should().NotContain(request => string.Equals(request.RequestUri!.Host, "api.github.com", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AVersionAlreadyInstalled_IsReadyWithoutDownloadingItAgain()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(Path.Combine(root, LoaderProtocol.VersionsDirectory, version));
        AddRelease(version, prerelease: true);
        ServeReleases();

        (await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None)).Should().Be(UpdateOutcome.Installed(version));
        github.WasRequested(ZipUrl(version)).Should().BeFalse();
        LastCheck().Should().Be(Start);
    }

    [Fact]
    public async Task ANetworkError_FailsAndRecordsNothing()
    {
        using TestLayer t = Begin();
        github.Answer(UpdateService.ReleasesUrl.AbsoluteUri, () => throw new HttpRequestException("No such host is known."));

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.Failed("No such host is known."));
        LastCheck().Should().BeNull();
    }

    [Fact]
    public async Task ATimedOutRequest_Fails()
    {
        using TestLayer t = Begin();
        github.Answer(UpdateService.ReleasesUrl.AbsoluteUri, () => throw new TaskCanceledException("timed out"));

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.Failed("the request to GitHub timed out"));
        LastCheck().Should().BeNull();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task AnHttpErrorFromTheList_Fails(HttpStatusCode status)
    {
        using TestLayer t = Begin();
        github.Answer(UpdateService.ReleasesUrl.AbsoluteUri, () => new HttpResponseMessage(status));

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Result.Should().Be(UpdateResult.Failed);
        outcome.Reason.Should().Contain($"GitHub answered {(int)status}");
        LastCheck().Should().BeNull();
    }

    [Fact]
    public async Task AnHttpErrorFromTheDownload_FailsAndRecordsNothing()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        AddRelease(version, prerelease: true);
        ServeReleases();
        github.Answer(ZipUrl(version), () => new HttpResponseMessage(HttpStatusCode.BadGateway));

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None);

        outcome.Reason.Should().Contain("GitHub answered 502");
        NothingInstalledOrRecorded(version);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"message\": \"Not Found\"}")]
    public async Task AListThatIsNotAListOfReleases_Fails(string body)
    {
        using TestLayer t = Begin();
        github.Answer(UpdateService.ReleasesUrl.AbsoluteUri, body);

        (await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None)).Result.Should().Be(UpdateResult.Failed);
        LastCheck().Should().BeNull();
    }

    [Fact]
    public async Task ABrokenSettingsFile_IsRestoredToTheLastKnownGood_AndTheCheckGoesOn()
    {
        using TestLayer t = Begin(settingsFile: "updates.enabled: maybe\n");
        t.Settings(s => s.PassThrough(UpdateSettings.Channel));
        string settings = SettingsFilePath();
        ServeReleases();

        (await Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None)).Result.Should().Be(UpdateResult.NoNewerVersion);
        ServiceLookup.Get<IFileReader>().ReadAllText(settings + ".broken").Should().Be("updates.enabled: maybe\n");
        ServiceLookup.Get<ISettings>().Read(UpdateSettings.Enabled).Should().BeTrue("version 0, every default, is restored");
    }

    [Fact]
    public async Task Cancellation_PropagatesAndRecordsNothing()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        AddRelease(version, prerelease: true);
        ServeReleases();
        using var cancel = new CancellationTokenSource();
        github.BeforeAnswer = request =>
        {
            if (request.RequestUri!.AbsoluteUri.EndsWith(".zip", StringComparison.Ordinal))
            {
                cancel.Cancel();
            }
        };

        Func<Task> act = () => Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, cancel.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        NothingInstalledOrRecorded(version);
    }

    [Fact]
    public async Task Progress_ReportsTheBytesSoFarUpToTheWholeFile()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        Dictionary<string, string> files = TestReleases.Files(version);
        files["large.bin"] = Incompressible(400_000);
        byte[] zip = TestReleases.Release(version, files);
        AddRelease(version, prerelease: true, zip: zip);
        ServeReleases();
        var progress = new RecordingProgress();

        UpdateOutcome outcome = await Service.CheckAndInstallAsync(UpdateRequest.AtStart, progress, CancellationToken.None);

        outcome.Should().Be(UpdateOutcome.Installed(version));
        progress.Reports.Count.Should().BeGreaterThan(1);
        progress.Reports.Select(report => report.Received).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
        progress.Reports[^1].Received.Should().Be(zip.Length);
        progress.Reports.Should().OnlyContain(report => report.Total == zip.Length, "each report carries the file's size");
    }

    [Fact]
    public async Task TheLoop_ChecksAtEachInterval_NotBefore()
    {
        using TestLayer t = Begin();
        ServeReleases();
        using var stop = new CancellationTokenSource();
        Task<NewerVersionReady?> run = Loop().RunUntilNewerVersionAsync(stop.Token);

        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
        clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(1));
        github.Requests.Should().BeEmpty("no check runs before the interval has passed");
        clock.Advance(TimeSpan.FromSeconds(1));
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
        ListReads().Should().ContainSingle();
        LastCheck().Should().Be(Start + TimeSpan.FromHours(6));
        clock.Advance(TimeSpan.FromHours(6));
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
        ListReads().Should().HaveCount(2);

        await stop.CancelAsync();
        (await run).Should().BeNull();
    }

    [Fact]
    public async Task TheLoop_WhileUpdatesAreOff_ChecksNothing_AndChecksOnceTheyAreOnAgain()
    {
        using TestLayer t = Begin();
        t.Settings(s => s.Override(UpdateSettings.Enabled, false));
        ServeReleases();
        using var stop = new CancellationTokenSource();
        Task<NewerVersionReady?> run = Loop().RunUntilNewerVersionAsync(stop.Token);

        for (int wait = 0; wait < 3; wait++)
        {
            (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
            clock.Advance(TimeSpan.FromHours(6));
        }

        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
        github.Requests.Should().BeEmpty();
        clock.Advance(TimeSpan.FromHours(2));
        t.Settings(s => s.Override(UpdateSettings.Enabled, true));
        await TheRestartedWaitChecksOnceAsync(run, TimeSpan.FromHours(6));

        await stop.CancelAsync();
        (await run).Should().BeNull();
    }

    [Fact]
    public async Task TheLoop_RestartsItsWait_WhenTheIntervalChanges()
    {
        using TestLayer t = Begin();
        ServeReleases();
        using var stop = new CancellationTokenSource();
        Task<NewerVersionReady?> run = Loop().RunUntilNewerVersionAsync(stop.Token);
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
        clock.Advance(TimeSpan.FromHours(2));

        t.Settings(s => s.Override(UpdateSettings.CheckInterval, TimeSpan.FromHours(1)));
        await TheRestartedWaitChecksOnceAsync(run, TimeSpan.FromHours(1));
        clock.Advance(TimeSpan.FromHours(1));
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(1));
        ListReads().Should().HaveCount(2);

        await stop.CancelAsync();
        (await run).Should().BeNull();
    }

    [Fact]
    public async Task TheLoop_KeepsItsWait_WhenAnotherSettingChanges()
    {
        using TestLayer t = Begin();
        ServeReleases();
        using var stop = new CancellationTokenSource();
        Task<NewerVersionReady?> run = Loop().RunUntilNewerVersionAsync(stop.Token);
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
        clock.Advance(TimeSpan.FromHours(2));

        t.Settings(s => s.Override(UpdateSettings.Channel, UpdateChannel.Internal));
        clock.Advance(TimeSpan.FromHours(4));
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
        ListReads().Should().ContainSingle("the wait under way ran its course and the check came first");

        await stop.CancelAsync();
        (await run).Should().BeNull();
    }

    [Fact]
    public async Task TheLoop_EndsWhenANewerVersionIsInstalled_WithTheRestartExitCode()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        ServeReleases();
        Task<NewerVersionReady?> run = Loop().RunUntilNewerVersionAsync(CancellationToken.None);
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
        clock.Advance(TimeSpan.FromHours(6));
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6), "nothing newer yet");

        AddRelease(version, prerelease: true);
        ServeReleases();
        clock.Advance(TimeSpan.FromHours(6));

        (await NextWaitAsync(run)).Should().BeNull("the loop ends instead of waiting again");
        NewerVersionReady? ready = await run;
        ready.Should().NotBeNull();
        ready!.Version.Should().Be(version);
        ready.ExitCode.Should().Be(LoaderProtocol.ExitRestartIntoNewerVersion).And.Be(75);
        Installed(version).Should().BeTrue();
    }

    [Fact]
    public async Task TheLoop_KeepsGoingAfterAFailedCheck()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        github.Answer(UpdateService.ReleasesUrl.AbsoluteUri, () => throw new HttpRequestException("No such host is known."));
        Task<NewerVersionReady?> run = Loop().RunUntilNewerVersionAsync(CancellationToken.None);
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
        clock.Advance(TimeSpan.FromHours(6));
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6), "a failed check is retried at the next interval");
        ListReads().Should().ContainSingle();

        AddRelease(version, prerelease: true);
        ServeReleases();
        clock.Advance(TimeSpan.FromHours(6));

        (await NextWaitAsync(run)).Should().BeNull();
        (await run)!.Version.Should().Be(version);
    }

    [Fact]
    public async Task TheLoop_WithABrokenSettingsFile_RestoresItAndKeepsGoing()
    {
        using TestLayer t = Begin(settingsFile: "updates.checkIntervalHours: soon\n");
        string settings = SettingsFilePath();
        ServeReleases();
        using var stop = new CancellationTokenSource();
        Task<NewerVersionReady?> run = Loop().RunUntilNewerVersionAsync(stop.Token);

        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
        clock.Advance(TimeSpan.FromHours(6));
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));
        github.Requests.Should().NotBeEmpty("the broken file is restored to version 0, every default, and the checks go on");
        ServiceLookup.Get<IFileReader>().Exists(settings + ".broken").Should().BeTrue();

        await stop.CancelAsync();
        (await run).Should().BeNull();
    }

    [Fact]
    public async Task TheLoop_CancelledWhileWaiting_EndsWithoutAVersion()
    {
        using TestLayer t = Begin();
        using var stop = new CancellationTokenSource();
        Task<NewerVersionReady?> run = new UpdateLoop(Service).RunUntilNewerVersionAsync(stop.Token);

        await stop.CancelAsync();

        (await run).Should().BeNull();
        github.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TheLoop_CancelledDuringACheck_EndsWithoutAVersionAndInstallsNothing()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        AddRelease(version, prerelease: true);
        ServeReleases();
        using var stop = new CancellationTokenSource();
        github.BeforeAnswer = request =>
        {
            if (request.RequestUri!.AbsoluteUri.EndsWith(".zip", StringComparison.Ordinal))
            {
                stop.Cancel();
            }
        };
        Task<NewerVersionReady?> run = Loop().RunUntilNewerVersionAsync(stop.Token);
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));

        clock.Advance(TimeSpan.FromHours(6));

        (await NextWaitAsync(run)).Should().BeNull();
        (await run).Should().BeNull();
        NothingInstalledOrRecorded(version);
    }

    [Fact]
    public async Task TheLoop_ReportsAFailedCheckOnStandardError()
    {
        using TestLayer t = Begin();
        github.Answer(UpdateService.ReleasesUrl.AbsoluteUri, () => throw new HttpRequestException("No such host is known."));
        using var stop = new CancellationTokenSource();
        Task<NewerVersionReady?> run = Loop().RunUntilNewerVersionAsync(stop.Token);
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));

        clock.Advance(TimeSpan.FromHours(6));
        (await NextWaitAsync(run)).Should().Be(TimeSpan.FromHours(6));

        console.Error.TrimEnd().Should().Be("The update check failed; Denice checks again at the next interval. No such host is known.");
        await stop.CancelAsync();
        (await run).Should().BeNull();
    }

    // D6, the long-running host over the real update loop, update service, fake GitHub, simulated disk and fake clock, with
    // the test-only long-running command (Denice ships none yet).
    [Fact]
    public async Task TheHost_AnIntervalCheckThatFindsNothing_KeepsTheCommandRunning()
    {
        using TestLayer t = Begin();
        ServeReleases();
        var command = new LongRunningTestCommand();
        Task<int> session = Host().RunAsync(command.RunAsync, CancellationToken.None);
        (await NextWaitAsync(session)).Should().Be(TimeSpan.FromHours(6));

        clock.Advance(TimeSpan.FromHours(6));
        (await NextWaitAsync(session)).Should().Be(TimeSpan.FromHours(6), "nothing newer, so the checks go on");

        ListReads().Should().ContainSingle();
        command.IsRunning.Should().BeTrue();
        command.Finish(0);
        (await session).Should().Be(0);
    }

    [Fact]
    public async Task TheHost_WhenANewerVersionIsReady_StopsTheCommandAndEndsWithTheRestartExitCode()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        AddRelease(version, prerelease: true);
        ServeReleases();
        var command = new LongRunningTestCommand();
        Task<int> session = Host().RunAsync(command.RunAsync, CancellationToken.None);
        (await NextWaitAsync(session)).Should().Be(TimeSpan.FromHours(6));
        command.IsRunning.Should().BeTrue();

        clock.Advance(TimeSpan.FromHours(6));

        (await session).Should().Be(LoaderProtocol.ExitRestartIntoNewerVersion).And.Be(75);
        command.WasStopped.Should().BeTrue();
        Installed(version).Should().BeTrue();
    }

    [Fact]
    public async Task TheHost_WhenTheCommandEndsFirst_ItsExitCodeWinsAndTheChecksStop()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        AddRelease(version, prerelease: true);
        ServeReleases();
        var command = new LongRunningTestCommand();
        Task<int> session = Host().RunAsync(command.RunAsync, CancellationToken.None);
        (await NextWaitAsync(session)).Should().Be(TimeSpan.FromHours(6));

        command.Finish(3);

        (await session).Should().Be(3);
        command.WasStopped.Should().BeFalse();
        clock.Advance(TimeSpan.FromHours(12));
        github.Requests.Should().BeEmpty("the checks stopped with the command");
        Installed(version).Should().BeFalse();
    }

    [Fact]
    public async Task TheHost_WithUpdatesSwitchedOff_ChecksNothingAndTheCommandRunsToCompletion()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        t.Settings(s => s.Override(UpdateSettings.Enabled, false));
        AddRelease(version, prerelease: true);
        ServeReleases();
        var command = new LongRunningTestCommand();
        Task<int> session = Host().RunAsync(command.RunAsync, CancellationToken.None);

        for (int interval = 0; interval < 3; interval++)
        {
            (await NextWaitAsync(session)).Should().Be(TimeSpan.FromHours(6));
            clock.Advance(TimeSpan.FromHours(6));
        }

        (await NextWaitAsync(session)).Should().Be(TimeSpan.FromHours(6));
        github.Requests.Should().BeEmpty();
        command.IsRunning.Should().BeTrue();
        command.Finish(0);
        (await session).Should().Be(0);
        Installed(version).Should().BeFalse();
    }

    [Fact]
    public async Task TheHost_AfterAFailedCheck_ReportsItAndKeepsTheCommandRunning()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        github.Answer(UpdateService.ReleasesUrl.AbsoluteUri, () => throw new HttpRequestException("No such host is known."));
        var command = new LongRunningTestCommand();
        Task<int> session = Host().RunAsync(command.RunAsync, CancellationToken.None);
        (await NextWaitAsync(session)).Should().Be(TimeSpan.FromHours(6));

        clock.Advance(TimeSpan.FromHours(6));
        (await NextWaitAsync(session)).Should().Be(TimeSpan.FromHours(6), "a failed check is retried at the next interval");

        console.Error.Should().Contain("The update check failed; Denice checks again at the next interval. No such host is known.");
        command.IsRunning.Should().BeTrue();
        AddRelease(version, prerelease: true);
        ServeReleases();
        clock.Advance(TimeSpan.FromHours(6));
        (await session).Should().Be(LoaderProtocol.ExitRestartIntoNewerVersion);
        command.WasStopped.Should().BeTrue();
    }

    [Fact]
    public async Task TheHost_WhenTheStartCheckInstallsANewerVersion_StopsTheCommandAndEndsWithTheRestartExitCodeAtOnce()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        AddRelease(version, prerelease: true);
        ServeReleases();
        var command = new LongRunningTestCommand();

        int exitCode = await HostAfterStartCheck(StartCheck()).RunAsync(command.RunAsync, CancellationToken.None);

        exitCode.Should().Be(LoaderProtocol.ExitRestartIntoNewerVersion);
        command.WasStopped.Should().BeTrue();
        Installed(version).Should().BeTrue();
        waits.Reader.TryRead(out _).Should().BeFalse("no interval passed: the session ended when the start check finished");
    }

    [Fact]
    public async Task TheHost_WhenTheStartCheckFindsANewerVersionAlreadyInstalled_EndsWithTheRestartExitCodeAtOnce()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(Path.Combine(root, LoaderProtocol.VersionsDirectory, version));
        AddRelease(version, prerelease: true);
        ServeReleases();
        var command = new LongRunningTestCommand();

        int exitCode = await HostAfterStartCheck(StartCheck()).RunAsync(command.RunAsync, CancellationToken.None);

        exitCode.Should().Be(LoaderProtocol.ExitRestartIntoNewerVersion);
        command.WasStopped.Should().BeTrue();
        github.WasRequested(ZipUrl(version)).Should().BeFalse("the version was already installed");
        waits.Reader.TryRead(out _).Should().BeFalse();
    }

    [Fact]
    public async Task TheHost_WhenTheStartCheckFindsNothing_TheIntervalChecksGoOn()
    {
        using TestLayer t = Begin();
        const string version = "0.1.300-pre-release+ccccccc";
        ServeReleases();
        var command = new LongRunningTestCommand();
        Task<int> session = HostAfterStartCheck(StartCheck()).RunAsync(command.RunAsync, CancellationToken.None);

        (await NextWaitAsync(session)).Should().Be(TimeSpan.FromHours(6));
        ListReads().Should().ContainSingle("the start check ran");
        command.IsRunning.Should().BeTrue();
        AddRelease(version, prerelease: true);
        ServeReleases();
        clock.Advance(TimeSpan.FromHours(6));

        (await session).Should().Be(LoaderProtocol.ExitRestartIntoNewerVersion);
        command.WasStopped.Should().BeTrue();
    }

    [Fact]
    public async Task TheHost_WhenTheStartCheckFails_ReportsItAndTheIntervalChecksGoOn()
    {
        using TestLayer t = Begin();
        github.Answer(UpdateService.ReleasesUrl.AbsoluteUri, () => throw new HttpRequestException("No such host is known."));
        var command = new LongRunningTestCommand();
        Task<int> session = HostAfterStartCheck(StartCheck()).RunAsync(command.RunAsync, CancellationToken.None);

        (await NextWaitAsync(session)).Should().Be(TimeSpan.FromHours(6));

        console.Error.Should().Contain("The update check failed; Denice checks again at the next interval. No such host is known.");
        command.IsRunning.Should().BeTrue();
        command.Finish(0);
        (await session).Should().Be(0);
    }

    [Fact]
    public async Task TheLoop_CancelledWhileTheStartCheckRuns_EndsWithoutWaitingForIt()
    {
        using TestLayer t = Begin();
        var startCheck = new TaskCompletionSource<UpdateOutcome>();
        using var stop = new CancellationTokenSource();
        Task<NewerVersionReady?> run = Loop().RunUntilNewerVersionAsync(startCheck.Task, stop.Token);

        await stop.CancelAsync();

        (await run).Should().BeNull();
        waits.Reader.TryRead(out _).Should().BeFalse();
    }

    [Fact]
    public async Task TheHost_WhenTheSessionIsEnded_StopsTheCommandAndTheChecks()
    {
        using TestLayer t = Begin();
        ServeReleases();
        var command = new LongRunningTestCommand();
        using var stop = new CancellationTokenSource();
        Task<int> session = Host().RunAsync(command.RunAsync, stop.Token);
        (await NextWaitAsync(session)).Should().Be(TimeSpan.FromHours(6));

        await stop.CancelAsync();

        Func<Task> ended = () => session;
        await ended.Should().ThrowAsync<OperationCanceledException>("the command's own answer to Ctrl-C stands");
        command.WasStopped.Should().BeTrue();
        clock.Advance(TimeSpan.FromHours(6));
        github.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TheHost_WhenTheCommandFailsAtOnce_StopsTheChecksAndRethrows()
    {
        using TestLayer t = Begin();
        Task<int> session = Host().RunAsync(_ => throw new InvalidOperationException("broken command"), CancellationToken.None);

        Func<Task> ended = () => session;
        await ended.Should().ThrowAsync<InvalidOperationException>().WithMessage("broken command");
        clock.Advance(TimeSpan.FromHours(6));
        github.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TheHost_RejectsMissingArguments()
    {
        using TestLayer t = Begin();
        Action noLoop = () => _ = new LongRunningHost((UpdateLoop)null!);
        Action noWatch = () => _ = new LongRunningHost((Func<CancellationToken, Task<NewerVersionReady?>>)null!);
        Func<Task> noCommand = () => new LongRunningHost(new UpdateLoop(Service)).RunAsync(null!, CancellationToken.None);

        noLoop.Should().Throw<ArgumentNullException>();
        noWatch.Should().Throw<ArgumentNullException>();
        await noCommand.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public void TheLoop_RejectsMissingArguments()
    {
        using TestLayer t = Begin();
        Action noUpdates = () => _ = new UpdateLoop(null!);

        noUpdates.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void TheNetworkService_BuildsAndDisposesWithoutTouchingTheNetwork()
    {
        using TestLayer t = Begin();
        Action build = () => new UpdateService().Dispose();

        build.Should().NotThrow();
    }

    [Fact]
    public void Constructor_RejectsMissingArguments()
    {
        using TestLayer t = Begin();
        Action noTrust = () => _ = new UpdateService(null, null!);

        noTrust.Should().Throw<ArgumentNullException>();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        service?.Dispose();
        github.Dispose();
    }

    private static bool IsReleaseList(ReadOnlyMemory<byte> signed) => signed.Length > 0 && signed.Span[0] == (byte)'[';

    private static string ZipUrl(string version, string rid = Rid) => $"{Downloads}{version}/denice-v{version}-{rid}.zip";

    private static Dictionary<string, object> Asset(string name, string url, long size) => new(StringComparer.Ordinal)
    {
        ["name"] = name,
        ["browser_download_url"] = url,
        ["size"] = size,
    };

    private static string Incompressible(int length)
    {
        var text = new StringBuilder(length);
        byte[] block = SHA256.HashData([1]);
        while (text.Length < length)
        {
            block = SHA256.HashData(block);
            text.Append(Convert.ToBase64String(block));
        }

        return text.ToString();
    }

    private static void RecordLastCheck(DateTimeOffset when) => LastUpdateCheck.Record(when);

    private static DateTimeOffset? LastCheck() => new LastUpdateCheck().Read();

    // Writes settings.yaml in the user data folder by hand, before anything reads it; returns its path.
    private static string SettingsFilePath() => Path.Combine(ServiceLookup.Get<IUserDataFolder>().Path, SettingsFileProvider.FileName);

    // Writes settings.yaml by hand, as it is when Denice starts: before anything reads a setting, since a hand edit is read
    // only at the next start.
    private static void WriteSettingsFile(string text)
    {
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(ServiceLookup.Get<IUserDataFolder>().Path);
        ServiceLookup.Get<IFileWriter>().WriteAllText(SettingsFilePath(), text);
    }

    // The test's layer: an install of the running version on the simulated disk, whose temporary install root is also the
    // user's home, started by the loader (or not) with the given entry in its version folder, with the fake clock and the
    // recorded console. The running version is a pre-release, so its user is on the pre-release channel; a test of the
    // default channel passes that setting through. The layer has its own restart signal for the update loop's waits, so a
    // settings change in another test never restarts this test's wait. A settings file given is written before any setting
    // is read, as a hand-written file is there before Denice starts.
    private TestLayer Begin(bool loader = true, string? entry = Entry, string running = Running, string? settingsFile = null)
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.SimulateFileSystem();
        root = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-update-");
        versionDirectory = Path.Combine(root, LoaderProtocol.VersionsDirectory, Running);
        Dictionary<string, string> variables = loader ? LoaderVariables() : new(StringComparer.Ordinal);
        variables["LOCALAPPDATA"] = root;
        t.Use(FakeEnvironment.Create(home: root, variables: variables))
            .Use(FixedBuildInfo.Create(running))
            .Use<TimeProvider>(clock)
            .Use(console.Console)
            .Shared(_ => new UpdateWaits());
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(root);
        if (settingsFile is not null)
        {
            WriteSettingsFile(settingsFile);
        }

        t.Settings(s => s.Override(UpdateSettings.Channel, UpdateChannel.PreRelease));
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(versionDirectory);
        if (entry is not null)
        {
            ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(versionDirectory, entry), "entry");
        }

        return t;
    }

    private Dictionary<string, string> LoaderVariables() => new(StringComparer.Ordinal)
    {
        [LoaderProtocol.EnvInstallRoot] = root,
        [LoaderProtocol.EnvLoaderPath] = Path.Combine(root, "denice"),
        [LoaderProtocol.EnvLoaderVersion] = "0.1.100-pre-release+aaaaaaa",
        [LoaderProtocol.EnvVersionDirectory] = versionDirectory,
    };

    // One GitHub release (as the REST API lists it) with this version's file for each rid, the .zip.sha256 beside each
    // when asked, and the files GitHub always carries besides; the zip and its checksum are served at their URLs.
    private void AddRelease(
        string version, bool prerelease, bool draft = false, string[]? rids = null, bool withChecksum = true, byte[]? zip = null)
    {
        ArgumentNullException.ThrowIfNull(version);
        byte[] release = zip ?? TestReleases.Release(version, TestReleases.Files(version));
        var assets = new List<object> { Asset("evidence.zip", "https://github.test/download/evidence.zip", 1) };
        foreach (string rid in rids ?? [Rid])
        {
            string name = $"denice-v{version}-{rid}.zip";
            assets.Add(Asset(name, ZipUrl(version, rid), release.Length));
            github.Answer(ZipUrl(version, rid), release);
            if (withChecksum)
            {
                assets.Add(Asset(name + ".sha256", ZipUrl(version, rid) + ".sha256", 100));
                github.Answer(ZipUrl(version, rid) + ".sha256", $"{Convert.ToHexStringLower(SHA256.HashData(release))}  {name}\n");
            }
        }

        string tag = version.Split('+')[0];
        releases.Add(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["tag_name"] = tag,
            ["draft"] = draft,
            ["prerelease"] = prerelease,
            ["assets"] = assets,
        });
    }

    // An update loop over the fake GitHub that reports each wait once it is on the fake clock.
    private UpdateLoop Loop() => new(Service, interval => waits.Writer.TryWrite(interval));

    // The long-running host over the update loop that reports each wait (see Loop).
    private LongRunningHost Host() => new(Loop());

    // The long-running host that first waits for the given start check, as Program wires it.
    private LongRunningHost HostAfterStartCheck(Task<UpdateOutcome> startCheck)
    {
        UpdateLoop loop = Loop();
        return new(ct => loop.RunUntilNewerVersionAsync(startCheck, ct));
    }

    // The check at this start, under way in the background as Program starts it.
    private Task<UpdateOutcome> StartCheck() =>
        Task.Run(() => Service.CheckAndInstallAsync(UpdateRequest.AtStart, null, CancellationToken.None));

    // The interval of the loop's next wait once that wait is on the fake clock (so moving the clock on reaches it), or
    // null when the loop ends instead of waiting again.
    private async Task<TimeSpan?> NextWaitAsync(Task loop)
    {
        Task<TimeSpan> wait = waits.Reader.ReadAsync().AsTask();
        return await Task.WhenAny(wait, loop).ConfigureAwait(false) == wait ? await wait.ConfigureAwait(false) : null;
    }

    // After a change to the update settings: the wait under way starts again at once with the interval, counts from the
    // change, and its check runs when it ends.
    private async Task TheRestartedWaitChecksOnceAsync(Task loop, TimeSpan interval)
    {
        (await NextWaitAsync(loop).ConfigureAwait(false)).Should().Be(interval, "the change restarts the wait under way");
        clock.Advance(interval - TimeSpan.FromSeconds(1));
        github.Requests.Should().BeEmpty("the restarted wait counts from the change");
        clock.Advance(TimeSpan.FromSeconds(1));
        (await NextWaitAsync(loop).ConfigureAwait(false)).Should().Be(interval);
        ListReads().Should().ContainSingle();
    }

    private void ServeReleases()
    {
        github.Answer(UpdateService.ReleasesUrl.AbsoluteUri, JsonSerializer.Serialize(releases));
        github.Answer(UpdateService.ReleasesSignatureUrl.AbsoluteUri, "{}");
    }

    // Each check reads the release list once.
    private IEnumerable<HttpRequestMessage> ListReads() =>
        github.Requests.Where(request => request.RequestUri! == UpdateService.ReleasesUrl);

    private bool Installed(string version) =>
        ServiceLookup.Get<IDirectoryEnumerator>().DirectoryExists(Path.Combine(root, LoaderProtocol.VersionsDirectory, version));

    private void NothingInstalledOrRecorded(string version)
    {
        Installed(version).Should().BeFalse();
        ServiceLookup.Get<IDirectoryEnumerator>()
            .DirectoryExists(Path.Combine(root, LoaderProtocol.VersionsDirectory, version + LoaderProtocol.PartialSuffix))
            .Should().BeFalse();
        LastCheck().Should().BeNull();
    }

    private sealed class RecordingProgress : IProgress<DownloadProgress>
    {
        public List<DownloadProgress> Reports { get; } = [];

        public void Report(DownloadProgress value) => Reports.Add(value);
    }
}
