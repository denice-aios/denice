// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Denice.Updates;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// The installer's OS code-signature check with genuinely signed files on the real platform: a release whose Denice
/// executables are signed by a pinned certificate installs; the same release with a different certificate pinned does
/// not. The files come from the shared signed fixtures (tests/Denice.CrossPlatform.Tests/Fixtures/CodeSignature), chosen
/// by the platform's own code-signature format, never by checking the OS; on Linux there is no OS code signature, so
/// both releases install on the checksum and cosign checks alone.
/// </summary>
public sealed class VersionInstallerSignatureTests
{
    private const string Version = "0.1.300-pre-release+ccccccc";
    private const string MacFixtureSigner =
        "2B:EA:8E:85:D4:18:37:7F:D9:46:45:ED:16:34:2C:3F:AD:AC:49:AC:AD:61:DC:7D:D1:2E:3E:BD:3E:8D:A6:4A";

    private const string WindowsFixtureSigner =
        "56:51:C6:CB:D1:6D:5E:08:DE:E0:4E:D6:42:DD:3B:88:2D:7B:4F:D9:FF:F0:0D:2F:1C:F7:DE:81:E5:E9:F7:18";

    private static readonly string NotPinned = string.Join(':', Enumerable.Repeat("00", 32));

    private static string Fixtures => Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "Fixtures", "CodeSignature");

    private static bool Authenticode => ServiceLookup.Get<IPlatformFileSystem>().CodeSignatureFormat == CodeSignatureFormat.Authenticode;

    /// <summary>Gets the rid whose entry the signed release carries.</summary>
    private static string Rid => Authenticode ? "win-x64" : "osx-arm64";

    private static string OtherRid => Authenticode ? "win-arm64" : "osx-x64";

    [Fact]
    public async Task AReleaseSignedByAPinnedCertificate_Installs()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        string root = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-signed-");
        var installer = new VersionInstaller(root, Rid, Trust(MacFixtureSigner, WindowsFixtureSigner));

        InstallOutcome outcome = await installer.InstallAsync(SignedRelease(), CancellationToken.None);

        outcome.Result.Should().Be(InstallResult.Installed);
    }

    [Fact]
    public async Task TwoDeniceInstallingOneVersionAtOnce_InstallItOnce_AndTheOneThatWaitedFindsItInstalled()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        // pkg-db4b63e03ad4: both start while the install lock is held, so they race for it the moment it is released.
        string root = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-race-");
        string versions = Path.Combine(root, LoaderProtocol.VersionsDirectory);
        string final = Path.Combine(versions, Version);
        byte[] release = SignedRelease();
        ReleaseTrust trust = Trust(MacFixtureSigner, WindowsFixtureSigner);
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(versions);

        // The lock polls end at once on a clock that stands still, so the installers' two-minute give-up never passes.
        InstantWaitClock clock = InstantWaitClock.Create();
        using TestLayer racing = TestLookup.Begin(Unfaked.Production).Use<TimeProvider>(clock);
        Task<InstallOutcome>[] installs;
        using (IDisposable? held = ServiceLookup.Get<IPlatformFileSystem>().TryLockExclusive(Path.Combine(versions, LoaderProtocol.InstallLock)))
        {
            held.Should().NotBeNull();
            installs =
            [
                new VersionInstaller(root, Rid, trust).InstallAsync(release, CancellationToken.None),
                new VersionInstaller(root, Rid, trust).InstallAsync(release, CancellationToken.None),
            ];

            // Each installer has put a lock poll on the clock: both are waiting for the lock.
            Task bothDone = Task.WhenAll(installs);
            (await ObservedClock.NextTimerAsync(clock.Waits, bothDone)).Should().NotBeNull();
            (await ObservedClock.NextTimerAsync(clock.Waits, bothDone)).Should().NotBeNull();
            installs.Should().OnlyContain(install => !install.IsCompleted, "both wait while another Denice holds the lock");
            ServiceLookup.Get<IDirectoryEnumerator>().DirectoryExists(final + LoaderProtocol.PartialSuffix).Should().BeFalse();
        }

        InstallOutcome[] outcomes = await Task.WhenAll(installs);

        outcomes.Select(outcome => outcome.Result).Should().BeEquivalentTo([InstallResult.Installed, InstallResult.AlreadyInstalled]);
        ServiceLookup.Get<IFileReader>().Exists(Path.Combine(final, LoaderProtocol.EntryFileName(Version, Rid))).Should().BeTrue();
        ServiceLookup.Get<IDirectoryEnumerator>().DirectoryExists(final + LoaderProtocol.PartialSuffix).Should().BeFalse();
    }

    [Fact]
    public async Task AnUnsignedFileSharingTheEntrysPrefix_IsNotCodeSignatureChecked()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        // The Rust entry's debug file (denice-v<version>-win-x64.pdb) was shipped once and refused as "not signed by
        // Denice": only the entry program itself carries a code signature; the checksums and cosign cover the rest.
        string root = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-debugfile-");
        var installer = new VersionInstaller(root, Rid, Trust(MacFixtureSigner, WindowsFixtureSigner));

        InstallOutcome outcome = await installer.InstallAsync(
            SignedRelease($"denice-v{Version}-{Rid}.pdb", "debug symbols"u8.ToArray()), CancellationToken.None);

        outcome.Result.Should().Be(InstallResult.Installed);
    }

    [Fact]
    public async Task AReleaseWithoutTheEntryOfItsRid_InstallsNothingWhereTheOsSigns()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);

        // The signed entry is the one named for this install's rid; an entry named for another rid does not stand in.
        string root = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-otherrid-");
        var installer = new VersionInstaller(root, OtherRid, Trust(MacFixtureSigner, WindowsFixtureSigner));

        Func<Task> act = () => installer.InstallAsync(SignedRelease(), CancellationToken.None);

        if (ServiceLookup.Get<IPlatformFileSystem>().CodeSignatureFormat == CodeSignatureFormat.None)
        {
            await act.Should().NotThrowAsync();
        }
        else
        {
            (await act.Should().ThrowAsync<InvalidDataException>())
                .WithMessage($"*'{LoaderProtocol.EntryFileName(Version, OtherRid)}' is not signed by Denice*");
        }
    }

    [Fact]
    public async Task AReleaseSignedByAnUnpinnedCertificate_InstallsNothingWhereTheOsSigns()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        string root = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-unpinned-");
        var installer = new VersionInstaller(root, Rid, Trust(NotPinned));

        Func<Task> act = () => installer.InstallAsync(SignedRelease(), CancellationToken.None);

        if (ServiceLookup.Get<IPlatformFileSystem>().CodeSignatureFormat == CodeSignatureFormat.None)
        {
            // No OS code signature on this platform: the checksum and cosign checks decide alone.
            await act.Should().NotThrowAsync();
        }
        else
        {
            (await act.Should().ThrowAsync<InvalidDataException>()).WithMessage("*is not signed by Denice*");
            ServiceLookup.Get<IDirectoryEnumerator>()
                .DirectoryExists(Path.Combine(root, LoaderProtocol.VersionsDirectory, Version)).Should().BeFalse();
        }
    }

    private static ReleaseTrust Trust(params string[] pins) =>
        new((_, _, _, _) => Task.FromResult<string?>(null), pins);

    private static string Sums(Dictionary<string, byte[]> files) => string.Concat(
        files.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{Convert.ToHexStringLower(SHA256.HashData(pair.Value))}  {pair.Key}\n"));

    /// <summary>The files CI signs, made of the fixture signed by the fixture certificate for this platform's format.</summary>
    private static Dictionary<string, byte[]> SignedFiles()
    {
        IFileReader reader = ServiceLookup.Get<IFileReader>();
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (Authenticode)
        {
            byte[] signed = reader.ReadAllBytes(Path.Combine(Fixtures, "windows", "signed.dll"));
            files["denice.exe"] = signed;
            files[LoaderProtocol.EntryFileName(Version, Rid)] = signed;
            files["Denice.Runtime.dll"] = signed;
        }
        else
        {
            files[LoaderProtocol.EntryFileName(Version, Rid)] = reader.ReadAllBytes(Path.Combine(Fixtures, "macos", "signed-macho"));
            string app = Path.Combine(Fixtures, "macos", "Signed.app");
            foreach (string relative in FilesUnder(app, string.Empty))
            {
                files["Denice.app/" + relative] = reader.ReadAllBytes(Path.Combine(app, relative));
            }
        }

        return files;
    }

    private static IEnumerable<string> FilesUnder(string directory, string prefix)
    {
        foreach (DirectoryChild child in ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(directory))
        {
            string relative = prefix + Path.GetFileName(child.FullPath);
            if (child.IsDirectory)
            {
                foreach (string nested in FilesUnder(child.FullPath, relative + "/"))
                {
                    yield return nested;
                }
            }
            else
            {
                yield return relative;
            }
        }
    }

    private static byte[] SignedRelease() => SignedRelease(null, []);

    /// <summary>The signed release, with one more (unsigned) file in the version folder when a name is given.</summary>
    private static byte[] SignedRelease(string? extraName, byte[] extraContent)
    {
        Dictionary<string, byte[]> files = SignedFiles();
        if (extraName is not null)
        {
            files[extraName] = extraContent;
        }

        var entries = files.ToDictionary(pair => $"versions/{Version}/{pair.Key}", pair => pair.Value, StringComparer.Ordinal);
        entries[$"versions/{Version}/SHA256SUMS"] = System.Text.Encoding.UTF8.GetBytes(Sums(files));
        entries[$"versions/{Version}/SHA256SUMS.cosign.bundle"] = "{}"u8.ToArray();
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (KeyValuePair<string, byte[]> pair in entries)
            {
                using Stream content = archive.CreateEntry(pair.Key).Open();
                content.Write(pair.Value);
            }
        }

        return stream.ToArray();
    }
}
