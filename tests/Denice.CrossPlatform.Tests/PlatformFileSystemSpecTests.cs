// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.Versioning;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Spec for <see cref="IPlatformFileSystem"/>. Every test asserts the spec through the interface and never branches
/// on OS; scaffolding (temp dirs, target dirs, marker files) is routed through the owned filesystem interfaces the
/// lookup gives a layer over production (<c>TestLookup.BeginReal()</c>, begun by each test), never a raw
/// <c>System.IO</c> call, and the impl under test is the real per-OS platform it gives
/// (<c>ServiceLookup.Get&lt;IPlatformFileSystem&gt;()</c>) — the per-OS assembly selected by the csproj. The same tests therefore prove identical behavior on macOS, Linux, and Windows,
/// each in its own CI leg.
/// </summary>
public sealed class PlatformFileSystemSpecTests : IDisposable
{
    private string root = string.Empty;

    [Fact]
    public void TryLockExclusive_IsHeldByOneHolderAtATime_AndFreedWhenDisposed()
    {
        using TestLayer layer = Begin();
        string lockPath = Path.Combine(root, ".lock");

        using (IDisposable? first = ServiceLookup.Get<IPlatformFileSystem>().TryLockExclusive(lockPath))
        {
            first.Should().NotBeNull();
            ServiceLookup.Get<IFileReader>().Exists(lockPath).Should().BeTrue();
            using IDisposable? second = ServiceLookup.Get<IPlatformFileSystem>().TryLockExclusive(lockPath);
            second.Should().BeNull();
        }

        using IDisposable? again = ServiceLookup.Get<IPlatformFileSystem>().TryLockExclusive(lockPath);
        again.Should().NotBeNull();
    }

    [Fact]
    public void TryLockExclusive_WhenTheLockFileCannotBeOpened_ThrowsIOExceptionNamingIt()
    {
        using TestLayer layer = Begin();

        // The lock file's directory does not exist, so the file can be neither created nor opened.
        string lockPath = Path.Combine(root, "missing-directory", ".lock");

        Action locking = () => ServiceLookup.Get<IPlatformFileSystem>().TryLockExclusive(lockPath)?.Dispose();

        locking.Should().Throw<IOException>().Which.Message.Should().Contain(lockPath);
    }

    [Fact]
    public void MakeLinkTarget_WhenLinkAbsent_CreatesTheLinkAtTheTarget()
    {
        using TestLayer layer = Begin();
        MakeTargetDirectory("target-a");
        string link = Path.Combine(root, "current");

        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "target-a");

        ServiceLookup.Get<IPlatformFileSystem>().ReadLinkTarget(link).Should().Be("target-a");
    }

    [Fact]
    public void MakeLinkTarget_CalledTwiceWithSameTarget_LeavesTheDirectoryWithExactlyTheLinkAndTarget()
    {
        using TestLayer layer = Begin();
        MakeTargetDirectory("target-a");
        string link = Path.Combine(root, "current");

        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "target-a");
        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "target-a");

        ServiceLookup.Get<IPlatformFileSystem>().ReadLinkTarget(link).Should().Be("target-a");

        // Tightened no-stray-temp assertion: the directory holds exactly the target and the link, nothing else — a
        // leftover temporary sibling would show up here.
        Entries().Should().BeEquivalentTo("target-a", "current");
    }

    [Fact]
    public void MakeLinkTarget_OverAnExistingLink_AtomicallyPointsAtTheNewTarget()
    {
        using TestLayer layer = Begin();
        MakeTargetDirectory("target-a");
        MakeTargetDirectory("target-b");
        string link = Path.Combine(root, "current");

        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "target-a");
        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "target-b");

        ServiceLookup.Get<IPlatformFileSystem>().ReadLinkTarget(link).Should().Be("target-b");
        Entries().Should().BeEquivalentTo("target-a", "target-b", "current");
    }

    [Fact]
    public void MakeLinkTarget_MultiSegmentTarget_RoundTripsByteIdenticalWithForwardSlashes()
    {
        using TestLayer layer = Begin();
        string link = Path.Combine(root, "current");

        // scan-resolutions #3: the raw target reads back byte-identical on all three OS, forward slashes preserved,
        // even for a multi-segment relative target whose destination does not yet exist.
        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "../versions/1.2.3");

        ServiceLookup.Get<IPlatformFileSystem>().ReadLinkTarget(link).Should().Be("../versions/1.2.3");
    }

    [Fact]
    public void MakeLinkTarget_WhenParentDirectoryMissing_CreatesTheParentDirectory()
    {
        using TestLayer layer = Begin();
        string link = Path.Combine(root, "nested", "deep", "current");

        // behavioral-uniformity-proven-by-spec: MakeLinkTarget creates any missing parent directory, identically on
        // all three OS (a managed Directory.CreateDirectory).
        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "target");

        DirectoryExists(Path.Combine(root, "nested", "deep")).Should().BeTrue();
        ServiceLookup.Get<IPlatformFileSystem>().ReadLinkTarget(link).Should().Be("target");
    }

    [Fact]
    public void MakeLinkTarget_ToADirectoryTarget_ResolvesAndTraversesAsADirectory()
    {
        using TestLayer layer = Begin();

        // refute-round2 option B: a link to a directory target resolves and traverses as a directory, identically on
        // all three OS (Windows infers the kind from the target inside its own impl; POSIX has no kind distinction).
        // Precondition: the target exists when the link is created — it does here.
        string targetDirectory = MakeTargetDirectory("target-a");
        string marker = Path.Combine(targetDirectory, "inside.txt");
        WriteText(marker, "reachable through the link");
        string link = Path.Combine(root, "current");

        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "target-a");

        DirectoryExists(link).Should().BeTrue();
        string throughLink = Path.Combine(link, "inside.txt");
        FileExists(throughLink).Should().BeTrue();
        ReadText(throughLink).Should().Be("reachable through the link");
    }

    [Fact]
    public void ReadLinkTarget_OnANonLink_ReturnsNull()
    {
        using TestLayer layer = Begin();
        string regularFile = Path.Combine(root, "not-a-link.txt");
        WriteText(regularFile, "plain file");

        ServiceLookup.Get<IPlatformFileSystem>().ReadLinkTarget(regularFile).Should().BeNull();
    }

    [Fact]
    public void IsLinkTarget_IsTrueForALinkAndFalseForANonLinkOrAbsentPath()
    {
        using TestLayer layer = Begin();
        MakeTargetDirectory("target-a");
        string link = Path.Combine(root, "current");
        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "target-a");
        string regularFile = Path.Combine(root, "plain.txt");
        WriteText(regularFile, "plain file");

        ServiceLookup.Get<IPlatformFileSystem>().IsLinkTarget(link).Should().BeTrue();
        ServiceLookup.Get<IPlatformFileSystem>().IsLinkTarget(regularFile).Should().BeFalse();
        ServiceLookup.Get<IPlatformFileSystem>().IsLinkTarget(Path.Combine(root, "absent")).Should().BeFalse();
    }

    [Fact]
    public void RemoveLinkTarget_RemovesTheLinkButLeavesTheTargetAndItsContents()
    {
        using TestLayer layer = Begin();
        string targetDirectory = MakeTargetDirectory("target-a");
        string marker = Path.Combine(targetDirectory, "keep.txt");
        WriteText(marker, "must survive");
        string link = Path.Combine(root, "current");
        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "target-a");

        ServiceLookup.Get<IPlatformFileSystem>().RemoveLinkTarget(link);

        ServiceLookup.Get<IPlatformFileSystem>().ReadLinkTarget(link).Should().BeNull();
        ServiceLookup.Get<IPlatformFileSystem>().IsLinkTarget(link).Should().BeFalse();
        DirectoryExists(targetDirectory).Should().BeTrue();
        FileExists(marker).Should().BeTrue();
    }

    [Fact]
    public void MakeLinkTarget_LeavesTheDirectoryWithExactlyTheExpectedEntries()
    {
        using TestLayer layer = Begin();
        MakeTargetDirectory("target-a");
        string link = Path.Combine(root, "current");

        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "target-a");

        Entries().Should().BeEquivalentTo("target-a", "current");
    }

    [Fact]
    public void MakeLinkTarget_OnARealFileOrDirectory_RefusesAndLeavesItUntouched()
    {
        using TestLayer layer = Begin();

        // scan-resolutions #4: MakeLinkTarget refuses a path that holds a real entry — proven for BOTH a real file
        // and a real directory — so a real file or directory is never replaced by a link.
        MakeTargetDirectory("target-a");

        string realFile = Path.Combine(root, "real.txt");
        WriteText(realFile, "keep me");

        Action pointOntoFile = () => ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(realFile, "target-a");

        pointOntoFile.Should().Throw<IOException>();
        ReadText(realFile).Should().Be("keep me");
        ServiceLookup.Get<IPlatformFileSystem>().IsLinkTarget(realFile).Should().BeFalse();

        string realDirectory = Path.Combine(root, "realdir");
        MakeDirectory(realDirectory);
        string directoryMarker = Path.Combine(realDirectory, "keep.txt");
        WriteText(directoryMarker, "must survive");

        Action pointOntoDirectory = () => ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(realDirectory, "target-a");

        pointOntoDirectory.Should().Throw<IOException>();
        DirectoryExists(realDirectory).Should().BeTrue();
        FileExists(directoryMarker).Should().BeTrue();
        ServiceLookup.Get<IPlatformFileSystem>().IsLinkTarget(realDirectory).Should().BeFalse();
    }

    [Fact]
    public void RemoveLinkTarget_OnARealFileOrDirectory_RefusesAndLeavesItUntouched()
    {
        using TestLayer layer = Begin();

        // scan-resolutions #4: RemoveLinkTarget refuses a path that holds a real entry — proven for BOTH a real file
        // and a real directory — so a real file or directory is never deleted.
        string realFile = Path.Combine(root, "real.txt");
        WriteText(realFile, "keep me");

        Action removeFile = () => ServiceLookup.Get<IPlatformFileSystem>().RemoveLinkTarget(realFile);

        removeFile.Should().Throw<IOException>();
        FileExists(realFile).Should().BeTrue();
        ReadText(realFile).Should().Be("keep me");

        string realDirectory = Path.Combine(root, "realdir");
        MakeDirectory(realDirectory);
        string directoryMarker = Path.Combine(realDirectory, "keep.txt");
        WriteText(directoryMarker, "must survive");

        Action removeDirectory = () => ServiceLookup.Get<IPlatformFileSystem>().RemoveLinkTarget(realDirectory);

        removeDirectory.Should().Throw<IOException>();
        DirectoryExists(realDirectory).Should().BeTrue();
        FileExists(directoryMarker).Should().BeTrue();
    }

    [Fact]
    public void IsCaseSensitive_MatchesTheFixtureFilesystemsObservedCaseFolding()
    {
        using TestLayer layer = Begin();

        // Independently observe the fixture filesystem's real case behavior through the owned reader: create a
        // lowercase-named file, then ask whether its case-flipped spelling resolves to an entry. A hit means the
        // filesystem folded the case (case-insensitive); a miss means the exact case was required (case-sensitive).
        // This is a real-disk fact the in-memory simulator cannot produce, and it is derived without assuming any
        // particular OS default (macOS APFS is case-insensitive, Linux ext4 case-sensitive, NTFS case-insensitive).
        string lower = Path.Combine(root, "casefixture.probe");
        WriteText(lower, "probe");
        string flipped = Path.Combine(root, "CASEFIXTURE.PROBE");
        bool observedCaseSensitive = !FileExists(flipped);

        // The real PosixFileSystem answers pathconf(_PC_CASE_SENSITIVE) natively on macOS (and falls back to the shared
        // probe on Linux). Either way its verdict for the fixture directory must equal the case folding the filesystem
        // was just observed to perform in that same directory — a wrong native answer or an inverted return would fail
        // here. Exercises the real IsCaseSensitive and, on macOS, the MacPosixVariant pathconf P/Invoke.
        ServiceLookup.Get<IPlatformFileSystem>().IsCaseSensitive(root).Should().Be(observedCaseSensitive);
    }

    [Fact]
    [SuppressMessage(
        "Denice.Architecture",
        "DN0101:OsDivergentFilesystemOnlyInCrossPlatform",
        Justification = "This lone pointed-integration test proves the real PosixFileSystem.MakeExecutable adds only the execute bits and preserves the file's other permission bits — a 0755 replace would leak group/other read onto a private file. That is a real-disk security property the in-memory simulator cannot verify (its exec bit is a single boolean flag), and IPlatformFileSystem exposes no owned raw Unix-mode get/set by design (the engine never needs one). Tim approved this ordinary DN0101 suppression on 2026-08-21 as the interim mechanism: raw-primitive test exceptions are suppressed the existing way and monitored manually until the signed-exception system lands, which will flag every unsigned exception so the backlog can be signed.")]
    public void ExecutableFlag_IsUniformlyProvenByNeedsExecutableFlag()
    {
        // Its own real-platform layer: the raw mode calls below act on the real disk, so the file must be there too.
        using TestLayer layer = Begin();
        string file = Path.Combine(root, "denice");
        WriteText(file, "binary");

        if (ExecutableBitsSupported())
        {
            // POSIX (scan-resolutions #5): set a distinctive non-default initial mode — owner read+write only, no
            // group, no other, no execute — then prove MakeExecutable adds ONLY the execute bits and leaves every
            // other bit exactly as it was. A fixed-mode 0755 replace (rwxr-xr-x) would introduce group/other read
            // bits and so fail this exact-equality assertion. MakeNonExecutable is the symmetric inverse: it removes
            // only the execute bits and restores the original mode.
            const UnixFileMode initialMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            const UnixFileMode executeBits =
                UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

            // The exact-mode set and read below have no owned-interface path by design: IPlatformFileSystem exposes
            // MakeExecutable/IsExecutable but no raw Unix-mode get/set (the engine never needs one), so this exact-bits
            // proof runs raw on real disk under the method-level DN0101 suppression Tim approved (see the attribute) —
            // an interim ordinary suppression, monitored manually until the signed-exception system lands.
            File.SetUnixFileMode(file, initialMode);

            ServiceLookup.Get<IPlatformFileSystem>().MakeExecutable(file);

            ServiceLookup.Get<IPlatformFileSystem>().IsExecutable(file).Should().BeTrue();
            File.GetUnixFileMode(file).Should().Be(initialMode | executeBits);
            ReadText(file).Should().Be("binary");

            ServiceLookup.Get<IPlatformFileSystem>().MakeNonExecutable(file);

            ServiceLookup.Get<IPlatformFileSystem>().IsExecutable(file).Should().BeFalse();
            File.GetUnixFileMode(file).Should().Be(initialMode);
        }
        else
        {
            // Windows: there is no executable bit, so the other three throw where NeedsExecutableFlag() is false.
            FluentActions.Invoking(() => ServiceLookup.Get<IPlatformFileSystem>().IsExecutable(file)).Should().Throw<PlatformNotSupportedException>();
            FluentActions.Invoking(() => ServiceLookup.Get<IPlatformFileSystem>().MakeExecutable(file)).Should().Throw<PlatformNotSupportedException>();
            FluentActions.Invoking(() => ServiceLookup.Get<IPlatformFileSystem>().MakeNonExecutable(file)).Should().Throw<PlatformNotSupportedException>();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (root.Length == 0)
        {
            return;
        }

        using TestLayer cleanup = TestLookup.BeginReal();
        try
        {
            ServiceLookup.Get<IDirectoryWriter>().DeleteDirectory(root, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // Nothing to clean up.
        }
    }

    // Bridges the platform capability check to the .NET platform-compatibility analyzer (CA1416). The spec branches
    // on the CAPABILITY NeedsExecutableFlag(), never on the OS, but the analyzer cannot see that a false-on-Windows
    // capability means the Unix-mode APIs below are unreachable on Windows. [UnsupportedOSPlatformGuard("windows")]
    // states that true invariant (NeedsExecutableFlag() is hard-false on Windows), so File.Get/SetUnixFileMode are
    // proven safe here without an OS branch (DN0009) and without suppressing CA1416.
    [UnsupportedOSPlatformGuard("windows")]
    private static bool ExecutableBitsSupported() => ServiceLookup.Get<IPlatformFileSystem>().NeedsExecutableFlag();

    private static void MakeDirectory(string path) => ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(path);

    private static void WriteText(string path, string contents) =>
        ServiceLookup.Get<IFileWriter>().WriteAllText(path, contents);

    private static string ReadText(string path) => ServiceLookup.Get<IFileReader>().ReadAllText(path);

    private static bool FileExists(string path) => ServiceLookup.Get<IFileReader>().Exists(path);

    private static bool DirectoryExists(string path) => ServiceLookup.Get<IDirectoryEnumerator>().DirectoryExists(path);

    /// <summary>Begins the test's layer over production and makes the test's fresh temporary directory. It sits
    /// directly on production (real-platform-tests): this tests the real platform on the real disk.</summary>
    private TestLayer Begin()
    {
        TestLayer layer = TestLookup.BeginReal();
        root = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-platform-spec-");
        return layer;
    }

    private string MakeTargetDirectory(string name)
    {
        string path = Path.Combine(root, name);
        MakeDirectory(path);
        return path;
    }

    private string[] Entries() =>
        ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(root)
            .Select(child => Path.GetFileName(child.FullPath)).OfType<string>().ToArray();
}
