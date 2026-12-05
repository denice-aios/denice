// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Denice.Updates;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Installing a downloaded release (pkg-a0206b25f619): the version is unpacked to <c>.partial</c>, every file is checked
/// against <c>SHA256SUMS</c>, and only a fully checked version is renamed into <c>versions/&lt;version&gt;</c>. A release
/// that fails any check leaves neither a version nor a partial folder behind. These run on the simulated file system,
/// whose platform has no OS code signature (as on Linux), with a stand-in cosign check; the real signature checks are
/// proven in <see cref="VersionInstallerSignatureTests"/> and <see cref="ReleaseSignatureTests"/>.
/// </summary>
public sealed class VersionInstallerTests
{
    private const string Version = "0.1.200-pre-release+bbbbbbb";
    private const string Rid = "osx-arm64";

    private string root = null!;
    private VersionInstaller installer = null!;

    private static ReleaseTrust AcceptingCosign { get; } =
        new((_, _, _, _) => Task.FromResult<string?>(null), DeniceSigningCertificates.Sha256Fingerprints.ToArray());

    /// <summary>A file in the version folder that shares the entry's prefix but is not the entry (a debug file).</summary>
    private static string DebugFile => $"denice-v{Version}-{Rid}.pdb";

    private string Final => Path.Combine(root, LoaderProtocol.VersionsDirectory, Version);

    private string Partial => Final + LoaderProtocol.PartialSuffix;

    [Fact]
    public async Task Install_ChecksAndRenamesTheVersionIntoPlace()
    {
        using TestLayer t = Begin();
        InstallOutcome outcome = await installer.InstallAsync(Release(Files()), CancellationToken.None);

        outcome.Should().Be(new InstallOutcome(InstallResult.Installed, Version));
        Read(Path.Combine(Final, "Denice.Runtime.dll")).Should().Be("runtime");
        Read(Path.Combine(Final, "de", "System.CommandLine.resources.dll")).Should().Be("german");
        Directories().DirectoryExists(Partial).Should().BeFalse();
    }

    [Fact]
    public async Task Install_KeepsTheExecutableFlagWhereThePlatformHasOne()
    {
        using TestLayer t = Begin();
        await installer.InstallAsync(Release(Files()), CancellationToken.None);

        IPlatformFileSystem platform = ServiceLookup.Get<IPlatformFileSystem>();
        string entry = Path.Combine(Final, $"denice-v{Version}-osx-arm64");
        string library = Path.Combine(Final, "Denice.Runtime.dll");
        if (platform.NeedsExecutableFlag())
        {
            platform.IsExecutable(entry).Should().BeTrue("the release marked the entry executable");
            platform.IsExecutable(library).Should().BeFalse("the release did not mark the library executable");
        }
        else
        {
            // Windows has no executable flag: whether a file runs depends on its type, not on a flag the install sets.
            ServiceLookup.Get<IFileReader>().Exists(entry).Should().BeTrue();
        }
    }

    [Fact]
    public async Task Install_OfAnInstalledVersion_ChangesNothing()
    {
        using TestLayer t = Begin();
        await installer.InstallAsync(Release(Files()), CancellationToken.None);

        InstallOutcome again = await installer.InstallAsync(Release(Files()), CancellationToken.None);

        again.Result.Should().Be(InstallResult.AlreadyInstalled);
    }

    [Fact]
    public async Task Install_ReplacesAStalePartialFolderFromAnInterruptedDownload()
    {
        using TestLayer t = Begin();
        IDirectoryWriter writer = ServiceLookup.Get<IDirectoryWriter>();
        writer.CreateDirectory(Partial);
        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(Partial, "leftover"), "x");

        InstallOutcome outcome = await installer.InstallAsync(Release(Files()), CancellationToken.None);

        outcome.Result.Should().Be(InstallResult.Installed);
        ServiceLookup.Get<IFileReader>().Exists(Path.Combine(Final, "leftover")).Should().BeFalse();
    }

    [Fact]
    public async Task Install_OfATamperedFile_InstallsNothing()
    {
        using TestLayer t = Begin();
        Dictionary<string, string> files = Files();
        string sums = Sums(files);
        files["Denice.Runtime.dll"] = "tampered";

        Func<Task> act = () => installer.InstallAsync(Release(files, sums), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*does not match its checksum*");
        NothingInstalled();
    }

    [Fact]
    public async Task Install_WithAFileNotInTheChecksums_InstallsNothing()
    {
        using TestLayer t = Begin();
        Dictionary<string, string> files = Files();
        string sums = Sums(files);
        files["extra.dll"] = "smuggled";

        Func<Task> act = () => installer.InstallAsync(Release(files, sums), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*not listed in SHA256SUMS*");
        NothingInstalled();
    }

    [Fact]
    public async Task Install_WithAListedFileMissing_InstallsNothing()
    {
        using TestLayer t = Begin();
        Dictionary<string, string> files = Files();
        string sums = Sums(files);
        files.Remove("Denice.Updates.dll");

        Func<Task> act = () => installer.InstallAsync(Release(files, sums), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*listed in SHA256SUMS but missing*");
        NothingInstalled();
    }

    [Fact]
    public async Task Install_WithoutChecksums_InstallsNothing()
    {
        using TestLayer t = Begin();
        Func<Task> act = () => installer.InstallAsync(Release(Files(), sums: null), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*no SHA256SUMS*");
        NothingInstalled();
    }

    [Fact]
    public async Task Install_WithAMalformedChecksumLine_InstallsNothing()
    {
        using TestLayer t = Begin();
        Func<Task> act = () => installer.InstallAsync(Release(Files(), "not a checksum line\n"), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*malformed line*");
        NothingInstalled();
    }

    [Fact]
    public async Task Install_OfAReleaseWithTwoVersions_IsRefused()
    {
        using TestLayer t = Begin();
        byte[] zip = Zip(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"versions/{Version}/a"] = "a",
            ["versions/0.1.300-pre-release+ccccccc/b"] = "b",
        });

        Func<Task> act = () => installer.InstallAsync(zip, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*exactly one versions/<version>/ folder*");
    }

    [Fact]
    public async Task Install_OfAnEntryThatLeavesItsVersionFolder_IsRefused()
    {
        using TestLayer t = Begin();
        byte[] zip = Zip(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"versions/{Version}/../../escaped"] = "x",
        });

        Func<Task> act = () => installer.InstallAsync(zip, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*leaves its version folder*");
        ServiceLookup.Get<IFileReader>().Exists(Path.Combine(root, "escaped")).Should().BeFalse();
    }

    [Fact]
    public async Task Install_WhoseCosignSignatureIsNotDenices_InstallsNothing()
    {
        using TestLayer t = Begin();
        var refusing = new VersionInstaller(
            root,
            Rid,
            new ReleaseTrust((_, _, _, _) => Task.FromResult<string?>("not Denice's release workflow"), []));

        Func<Task> act = () => refusing.InstallAsync(Release(Files()), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*not Denice's release workflow*");
        NothingInstalled();
    }

    [Fact]
    public async Task Install_WithoutACosignBundle_InstallsNothing()
    {
        using TestLayer t = Begin();
        Dictionary<string, string> files = Files();
        byte[] zip = Zip(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [$"versions/{Version}/SHA256SUMS"] = Sums(files),
            [$"versions/{Version}/Denice.Runtime.dll"] = files["Denice.Runtime.dll"],
            [$"versions/{Version}/Denice.Updates.dll"] = files["Denice.Updates.dll"],
            [$"versions/{Version}/denice-v{Version}-osx-arm64"] = files[$"denice-v{Version}-osx-arm64"],
            [$"versions/{Version}/de/System.CommandLine.resources.dll"] = files["de/System.CommandLine.resources.dll"],
        });

        Func<Task> act = () => installer.InstallAsync(zip, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*no SHA256SUMS.cosign.bundle*");
        NothingInstalled();
    }

    [Fact]
    public async Task TheCosignCheck_IsGivenExactlyTheChecksumsFileAndBundle()
    {
        using TestLayer t = Begin();
        byte[]? seenChecksums = null;
        string? seenBundle = null;
        var recording = new VersionInstaller(root, Rid, new ReleaseTrust(
            (checksums, bundle, _, _) =>
            {
                seenChecksums = checksums.ToArray();
                seenBundle = bundle;
                return Task.FromResult<string?>(null);
            },
            []));

        await recording.InstallAsync(Release(Files()), CancellationToken.None);

        Encoding.UTF8.GetString(seenChecksums!).Should().Be(Sums(Files()));
        seenBundle.Should().Be("{}");
    }

    [Theory]
    [InlineData("0.1.200-internal+bbbbbbb", "fast")]
    [InlineData("0.1.200-pre-release+bbbbbbb", "dev")]
    [InlineData("0.1.200+bbbbbbb", "main")]
    public async Task EachChannel_MustBeSignedByItsOwnBranchsReleaseWorkflow(string version, string branch)
    {
        using TestLayer t = Begin();
        string? seenSigner = null;
        var recording = new VersionInstaller(root, Rid, new ReleaseTrust(
            (_, _, signer, _) =>
            {
                seenSigner = signer;
                return Task.FromResult<string?>(null);
            },
            []));

        await recording.InstallAsync(TestReleases.Release(version, TestReleases.Files(version)), CancellationToken.None);

        seenSigner.Should().Be($@"^https://github\.com/denice-aios/denice/\.github/workflows/ci\.yml@refs/heads/{branch}$");
    }

    [Theory]
    [InlineData("0.1.200-working+bbbbbbb")]
    [InlineData("0.1.200-pr-22+bbbbbbb")]
    public async Task AVersionOnNoReleaseChannel_IsRefusedWithoutACosignCheck(string version)
    {
        using TestLayer t = Begin();
        bool checkedCosign = false;
        var recording = new VersionInstaller(root, Rid, new ReleaseTrust(
            (_, _, _, _) =>
            {
                checkedCosign = true;
                return Task.FromResult<string?>(null);
            },
            []));

        Func<Task> act = () => recording.InstallAsync(TestReleases.Release(version, TestReleases.Files(version)), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*is not on a release channel*");
        checkedCosign.Should().BeFalse();
        Directories().DirectoryExists(Path.Combine(root, LoaderProtocol.VersionsDirectory, version)).Should().BeFalse();
    }

    [Fact]
    public async Task AnotherFileSharingTheEntrysPrefix_IsCoveredByTheChecksums()
    {
        using TestLayer t = Begin();
        Dictionary<string, string> files = WithDebugFile(Files());
        string sums = Sums(files);
        files[DebugFile] = "tampered";

        Func<Task> act = () => installer.InstallAsync(Release(files, sums), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage($"*'{DebugFile}' does not match its checksum*");
        NothingInstalled();
    }

    [Fact]
    public async Task AnotherFileSharingTheEntrysPrefix_MustBeListedInTheChecksums()
    {
        using TestLayer t = Begin();
        Dictionary<string, string> files = Files();
        string sums = Sums(files);

        Func<Task> act = () => installer.InstallAsync(Release(WithDebugFile(files), sums), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage($"*'{DebugFile}' is not listed in SHA256SUMS*");
        NothingInstalled();
    }

    [Fact]
    public async Task AnotherFileSharingTheEntrysPrefix_IsInTheChecksumsTheCosignCheckSigns()
    {
        using TestLayer t = Begin();
        byte[]? seenChecksums = null;
        var recording = new VersionInstaller(root, Rid, new ReleaseTrust(
            (checksums, _, _, _) =>
            {
                seenChecksums = checksums.ToArray();
                return Task.FromResult<string?>(null);
            },
            []));

        await recording.InstallAsync(Release(WithDebugFile(Files())), CancellationToken.None);

        Encoding.UTF8.GetString(seenChecksums!).Should().Contain($"  {DebugFile}\n");
    }

    [Fact]
    public async Task Install_WhileAnotherDeniceKeepsTheInstallLock_GivesUpAfterTwoMinutesWithAClearError()
    {
        // Time moves only by the poll delays the installer itself requests (ObservedClock): stepping the clock blind
        // raced the installer's continuation on the thread pool, which could finish between two reads of IsCompleted.
        var clock = new FakeTimeProvider();
        var timers = Channel.CreateUnbounded<TimeSpan>();
        DateTimeOffset start = clock.GetUtcNow();
        using TestLayer waiting = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(ObservedClock.Create(clock, timers.Writer));
        waiting.SimulateFileSystem();
        string waitingRoot = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-install-");
        string lockPath = Path.Combine(waitingRoot, LoaderProtocol.VersionsDirectory, LoaderProtocol.InstallLock);
        using IDisposable? held = ServiceLookup.Get<IPlatformFileSystem>().TryLockExclusive(lockPath);

        Task<InstallOutcome> install =
            new VersionInstaller(waitingRoot, Rid, AcceptingCosign).InstallAsync(Release(Files()), CancellationToken.None);
        while (true)
        {
            Task<TimeSpan> poll = timers.Reader.ReadAsync().AsTask();
            if (await Task.WhenAny(poll, install) == install)
            {
                break;
            }

            // The installer is parked in the poll delay it just requested; it cannot finish until the clock moves.
            install.IsCompleted.Should().BeFalse();
            clock.Advance(await poll);
        }

        (await install.Awaiting(task => task).Should().ThrowAsync<IOException>())
            .WithMessage($"Another Denice held '*{LoaderProtocol.InstallLock}' for 120 seconds*nothing was installed.");
        clock.GetUtcNow().Should().BeOnOrAfter(start + TimeSpan.FromMinutes(2));
        ServiceLookup.Get<IDirectoryEnumerator>()
            .DirectoryExists(Path.Combine(waitingRoot, LoaderProtocol.VersionsDirectory, Version)).Should().BeFalse();
    }

    [Fact]
    public void Constructor_RejectsMissingArguments()
    {
        using TestLayer t = Begin();
        Action noRoot = () => _ = new VersionInstaller(string.Empty, Rid);
        Action noRid = () => _ = new VersionInstaller(root, string.Empty);
        Action noTrust = () => _ = new VersionInstaller(root, Rid, null!);

        noRoot.Should().Throw<ArgumentException>();
        noRid.Should().Throw<ArgumentException>();
        noTrust.Should().Throw<ArgumentNullException>();
    }

    private static Dictionary<string, string> Files() => TestReleases.Files(Version);

    private static Dictionary<string, string> WithDebugFile(Dictionary<string, string> files)
    {
        files[DebugFile] = "debug symbols";
        return files;
    }

    private static string Sums(Dictionary<string, string> files) => TestReleases.Sums(files);

    private static byte[] Release(Dictionary<string, string> files) => TestReleases.Release(Version, files);

    private static byte[] Release(Dictionary<string, string> files, string? sums) => TestReleases.Release(Version, files, sums);

    private static byte[] Zip(Dictionary<string, string> entries) => TestReleases.Zip(entries);

    private static IDirectoryEnumerator Directories() => ServiceLookup.Get<IDirectoryEnumerator>();

    private static string Read(string path) => ServiceLookup.Get<IFileReader>().ReadAllText(path);

    // The test's layer: the real services over a simulated disk, with a fresh temporary install root and its installer.
    private TestLayer Begin()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.SimulateFileSystem();
        root = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-install-");
        installer = new VersionInstaller(root, Rid, AcceptingCosign);
        return t;
    }

    private void NothingInstalled()
    {
        Directories().DirectoryExists(Final).Should().BeFalse();
        Directories().DirectoryExists(Partial).Should().BeFalse();
    }
}
