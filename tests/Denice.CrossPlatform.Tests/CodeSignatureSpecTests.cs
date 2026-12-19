// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Frozen;
using System.Collections.Generic;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Spec for <see cref="IPlatformFileSystem.CheckCodeSignature"/> against REAL signatures. The fixtures under
/// <c>Fixtures/CodeSignature</c> were signed with throwaway self-signed, untrusted code-signing certificates the same
/// way CI signs Denice (<c>codesign --options runtime</c> on macOS, Authenticode SHA-256 on Windows; see
/// <c>make-Fixtures.sh</c> there), so a pinned fixture certificate stands in for Denice's pinned certificate. Every test
/// runs on every OS through the real per-OS platform and never branches on the OS: it picks the fixture set by the
/// platform's own <see cref="IPlatformFileSystem.CodeSignatureFormat"/>, and on Linux (no OS code signature) every
/// check is expected to be <see cref="CodeSignatureStatus.NotApplicable"/>. Fixture copies are made in a temporary
/// directory through the owned filesystem services, so a test may modify its copy.
/// </summary>
public sealed class CodeSignatureSpecTests : IDisposable
{
    // The Windows fixture: a small managed PE signed with the fixture certificate (Authenticode, SHA-256), and the same
    // file unsigned. The offset lies in hashed section data (osslsigncode verify reports a digest mismatch after the flip).
    private const int WindowsTamperOffset = 0x400;
    private const string WindowsSigner =
        "56:51:C6:CB:D1:6D:5E:08:DE:E0:4E:D6:42:DD:3B:88:2D:7B:4F:D9:FF:F0:0D:2F:1C:F7:DE:81:E5:E9:F7:18";

    private static readonly string NotPinned = string.Join(':', Enumerable.Repeat("00", 32));

    // The macOS fixtures: a thin x86_64 Mach-O signed with the fixture certificate (and the same file unsigned and
    // ad-hoc signed), and a minimal app bundle signed with it. Offset 0x800 lies in the first code page (hashed), past
    // the load commands. On Linux the same files are passed in and never read.
    private static readonly SignatureFixtures MacOS = new(
        "macos",
        "signed-macho",
        "unsigned-macho",
        0x800,
        "2B:EA:8E:85:D4:18:37:7F:D9:46:45:ED:16:34:2C:3F:AD:AC:49:AC:AD:61:DC:7D:D1:2E:3E:BD:3E:8D:A6:4A",
        [
            new("the signed app bundle", "Signed.app", null, 0, CodeSignatureStatus.Valid),
            new("the app bundle with its sealed Info.plist modified", "Signed.app", "Signed.app/Contents/Info.plist", 0, CodeSignatureStatus.Invalid),
            new("the app bundle with its executable modified", "Signed.app", "Signed.app/Contents/MacOS/Signed", 0x800, CodeSignatureStatus.Invalid),
            new("the ad-hoc signed Mach-O (no signing certificate)", "adhoc-macho", null, 0, CodeSignatureStatus.UnpinnedSigner),
        ]);

    private static readonly FrozenDictionary<CodeSignatureFormat, SignatureFixtures> FixturesByFormat =
        new Dictionary<CodeSignatureFormat, SignatureFixtures>
        {
            [CodeSignatureFormat.None] = MacOS,
            [CodeSignatureFormat.AppleCodeSignature] = MacOS,
            [CodeSignatureFormat.Authenticode] = new(
                "windows",
                "signed.dll",
                "unsigned.dll",
                WindowsTamperOffset,
                WindowsSigner,
                []),
        }.ToFrozenDictionary();

    private string root = string.Empty;

    private static SignatureFixtures Fixtures => FixturesByFormat[ServiceLookup.Get<IPlatformFileSystem>().CodeSignatureFormat];

    private static string FixtureDirectory => Path.Combine(
        ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "Fixtures", "CodeSignature", Fixtures.Directory);

    private static bool HasNoOsSignature => ServiceLookup.Get<IPlatformFileSystem>().CodeSignatureFormat == CodeSignatureFormat.None;

    [Fact]
    public void CheckCodeSignature_WhenTheSignerIsPinned_IsValid()
    {
        using TestLayer layer = Begin();
        CodeSignatureCheck check = ServiceLookup.Get<IPlatformFileSystem>().CheckCodeSignature(CopyIn(Fixtures.Signed), [Fixtures.Signer]);

        check.Status.Should().Be(ExpectedHere(CodeSignatureStatus.Valid), check.Detail);
        check.SignerSha256.Should().Be(HasNoOsSignature ? null : Fixtures.Signer);
    }

    [Fact]
    public void CheckCodeSignature_WhenTheSignerIsPinnedAmongOthers_IsValid()
    {
        using TestLayer layer = Begin();
        CodeSignatureCheck check = ServiceLookup.Get<IPlatformFileSystem>().CheckCodeSignature(CopyIn(Fixtures.Signed), [NotPinned, Fixtures.Signer]);

        check.Status.Should().Be(ExpectedHere(CodeSignatureStatus.Valid), check.Detail);
    }

    [Fact]
    public void CheckCodeSignature_WhenTheSignerIsNotPinned_IsUnpinnedAndNamesTheSigner()
    {
        using TestLayer layer = Begin();
        CodeSignatureCheck check = ServiceLookup.Get<IPlatformFileSystem>().CheckCodeSignature(CopyIn(Fixtures.Signed), [NotPinned]);

        check.Status.Should().Be(ExpectedHere(CodeSignatureStatus.UnpinnedSigner), check.Detail);
        check.SignerSha256.Should().Be(HasNoOsSignature ? null : Fixtures.Signer);
    }

    [Fact]
    public async Task CheckCodeSignature_WhenTheSignedFileWasModified_IsInvalid()
    {
        using TestLayer layer = Begin();
        string copy = CopyIn(Fixtures.Signed);
        await FlipByteAsync(copy, Fixtures.TamperOffset);

        CodeSignatureCheck check = ServiceLookup.Get<IPlatformFileSystem>().CheckCodeSignature(copy, [Fixtures.Signer]);

        check.Status.Should().Be(ExpectedHere(CodeSignatureStatus.Invalid), check.Detail);
    }

    [Fact]
    public void CheckCodeSignature_WhenTheFileIsUnsigned_IsNotSigned()
    {
        using TestLayer layer = Begin();
        CodeSignatureCheck check = ServiceLookup.Get<IPlatformFileSystem>().CheckCodeSignature(CopyIn(Fixtures.Unsigned), [Fixtures.Signer]);

        check.Status.Should().Be(ExpectedHere(CodeSignatureStatus.NotSigned), check.Detail);
        check.SignerSha256.Should().BeNull();
    }

    [Fact]
    public void CheckCodeSignature_WhenTheFileIsMissing_IsInvalid()
    {
        using TestLayer layer = Begin();
        CodeSignatureCheck check = ServiceLookup.Get<IPlatformFileSystem>().CheckCodeSignature(Path.Combine(root, "missing"), [Fixtures.Signer]);

        check.Status.Should().Be(ExpectedHere(CodeSignatureStatus.Invalid), check.Detail);
    }

    [Fact]
    public async Task CheckCodeSignature_FormatSpecificCases_HaveTheirExpectedStatus()
    {
        using TestLayer layer = Begin();
        foreach (SignatureCase signatureCase in Fixtures.ExtraCases)
        {
            string copy = CopyIn(signatureCase.Path);
            if (signatureCase.TamperFile is not null)
            {
                await FlipByteAsync(Path.Combine(root, signatureCase.TamperFile), signatureCase.TamperOffset);
            }

            CodeSignatureCheck check = ServiceLookup.Get<IPlatformFileSystem>().CheckCodeSignature(copy, [Fixtures.Signer]);

            check.Status.Should().Be(ExpectedHere(signatureCase.Expected), $"{signatureCase.Description}: {check.Detail}");
            DeleteCopy(signatureCase.Path);
        }
    }

    [Fact]
    public void CheckCodeSignature_WhenAPinIsMalformed_Throws()
    {
        using TestLayer layer = Begin();
        Action act = () => ServiceLookup.Get<IPlatformFileSystem>().CheckCodeSignature(CopyIn(Fixtures.Signed), [Fixtures.Signer, "not-a-fingerprint"]);

        act.Should().Throw<ArgumentException>().WithMessage("*not-a-fingerprint*");
    }

    [Fact]
    public void CheckCodeSignature_WhenThePathIsEmpty_Throws()
    {
        using TestLayer layer = Begin();
        Action act = () => ServiceLookup.Get<IPlatformFileSystem>().CheckCodeSignature(string.Empty, [Fixtures.Signer]);

        act.Should().Throw<ArgumentException>();
    }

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

    // What a check reports on this platform: the given status where the OS has a code signature, NotApplicable where it
    // has none (Linux).
    private static CodeSignatureStatus ExpectedHere(CodeSignatureStatus withAnOsSignature) =>
        HasNoOsSignature ? CodeSignatureStatus.NotApplicable : withAnOsSignature;

    private static void CopyTree(string source, string destination)
    {
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(destination);
        foreach (DirectoryChild child in ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(source))
        {
            string target = Path.Combine(destination, Path.GetFileName(child.FullPath));
            if (child.IsDirectory)
            {
                CopyTree(child.FullPath, target);
            }
            else
            {
                ServiceLookup.Get<IFileWriter>().Copy(child.FullPath, target);
            }
        }
    }

    private static async Task FlipByteAsync(string path, int offset)
    {
        byte[] bytes = ServiceLookup.Get<IFileReader>().ReadAllBytes(path);
        bytes[offset] ^= 0xFF;
        await ServiceLookup.Get<IFileWriter>().WriteAllBytesAsync(path, bytes, CancellationToken.None).ConfigureAwait(false);
    }

    // Begins the test's layer over production and makes the test's fresh temporary directory.
    // It sits directly on production (real-platform-tests): the OS checks the signature of a real file on the real disk.
    private TestLayer Begin()
    {
        TestLayer layer = TestLookup.BeginReal();
        root = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-code-signature-");
        return layer;
    }

    // Copies a fixture file or bundle into the temporary directory and returns the copy's path.
    private string CopyIn(string relative)
    {
        string source = Path.Combine(FixtureDirectory, relative);
        string destination = Path.Combine(root, relative);
        if (ServiceLookup.Get<IDirectoryEnumerator>().DirectoryExists(source))
        {
            CopyTree(source, destination);
        }
        else
        {
            ServiceLookup.Get<IFileWriter>().Copy(source, destination);
        }

        return destination;
    }

    private void DeleteCopy(string relative)
    {
        string copy = Path.Combine(root, relative);
        if (ServiceLookup.Get<IDirectoryEnumerator>().DirectoryExists(copy))
        {
            ServiceLookup.Get<IDirectoryWriter>().DeleteDirectory(copy, recursive: true);
        }
        else
        {
            ServiceLookup.Get<IFileWriter>().DeleteFile(copy);
        }
    }

    // One OS's fixture set: the directory under Fixtures/CodeSignature, the signed and unsigned files, a byte offset whose
    // change breaks the signed file's signature, the fixture certificate's SHA-256 fingerprint, and the cases only that
    // format has.
    private sealed record SignatureFixtures(
        string Directory,
        string Signed,
        string Unsigned,
        int TamperOffset,
        string Signer,
        IReadOnlyList<SignatureCase> ExtraCases);

    // A format-specific case: a fixture to copy, an optional file inside the copy and the offset of the byte flipped in
    // it, and the status the check must report.
    private sealed record SignatureCase(
        string Description,
        string Path,
        string? TamperFile,
        int TamperOffset,
        CodeSignatureStatus Expected);
}
