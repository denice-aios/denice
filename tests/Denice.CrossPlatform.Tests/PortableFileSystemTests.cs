// Copyright (c) Denice.ai. All rights reserved.

using System.IO;
using System.Linq;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Drives the shared helpers every per-OS file system reuses — the case-sensitivity fallback probe and the managed
/// symlink removal — directly on a real temporary directory, so they are proven on every OS and not only where a
/// per-OS implementation happens to call them. Each test begins a layer over production.
/// </summary>
public sealed class PortableFileSystemTests : IDisposable
{
    private string root = string.Empty;

    [Fact]
    public void ProbeCaseSensitive_AgreesWithThePlatformsOwnAnswer()
    {
        using TestLayer layer = Begin();
        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(root, "Probe.txt"), "probe");

        bool probed = ServiceLookup.Get<IPortableFileSystem>().ProbeCaseSensitive(root);

        probed.Should().Be(ServiceLookup.Get<IPlatformFileSystem>().IsCaseSensitive(root));
    }

    [Fact]
    public void ProbeCaseSensitive_WithNothingProbeable_DefaultsToCaseSensitive()
    {
        using TestLayer layer = Begin();
        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(root, "1234"), "no letters");

        ServiceLookup.Get<IPortableFileSystem>().ProbeCaseSensitive(root).Should().BeTrue();
    }

    [Fact]
    public void DeleteLinkEntry_RemovesADirectoryLinkButLeavesItsTarget()
    {
        using TestLayer layer = Begin();
        string target = Path.Combine(root, "target");
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(target);
        string link = Path.Combine(root, "current");
        ServiceLookup.Get<IPlatformFileSystem>().MakeLinkTarget(link, "target");

        ServiceLookup.Get<IPortableFileSystem>().DeleteLinkEntry(link, isLink: true);

        Entries().Should().BeEquivalentTo("target");
    }

    [Fact]
    public void DeleteLinkEntry_WhenThePathIsNotALink_LeavesItUntouched()
    {
        using TestLayer layer = Begin();
        string file = Path.Combine(root, "real.txt");
        ServiceLookup.Get<IFileWriter>().WriteAllText(file, "real");

        ServiceLookup.Get<IPortableFileSystem>().DeleteLinkEntry(file, isLink: false);

        Entries().Should().BeEquivalentTo("real.txt");
    }

    /// <inheritdoc />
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

    /// <summary>Begins the test's layer over production and makes the test's fresh temporary directory. It sits
    /// directly on production (real-platform-tests): this tests the real platform on the real disk.</summary>
    private TestLayer Begin()
    {
        TestLayer layer = TestLookup.BeginReal();
        root = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-shared-spec-");
        return layer;
    }

    private string[] Entries() =>
        ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(root)
            .Select(child => Path.GetFileName(child.FullPath)).OfType<string>().ToArray();
}
