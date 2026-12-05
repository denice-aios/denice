// Copyright (c) Denice.ai. All rights reserved.

using System.Collections.Generic;
using System.IO;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Denice.Updates;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Denice Runtime's side of the loader handshake: it recognises a loader start from the four protocol variables and
/// records that it started in its version folder, which is what lets the loader keep it and remove older versions.
/// </summary>
public sealed class LoaderHandshakeTests
{
    private const string LoaderVersion = "0.1.100-pre-release+aaaaaaa";

    private string root = null!;
    private string versionDirectory = null!;

    [Fact]
    public void Read_WithoutTheLoaderVariables_IsNoHandshake()
    {
        using TestLayer t = Begin();
        t.Use(FakeEnvironment.Create(home: root, variables: new Dictionary<string, string>(System.StringComparer.Ordinal)));

        LoaderHandshake.Read().Should().BeNull();
    }

    [Theory]
    [InlineData(LoaderProtocol.EnvInstallRoot)]
    [InlineData(LoaderProtocol.EnvLoaderPath)]
    [InlineData(LoaderProtocol.EnvLoaderVersion)]
    [InlineData(LoaderProtocol.EnvVersionDirectory)]
    public void Read_WithAnyVariableMissing_IsNoHandshake(string missing)
    {
        using TestLayer t = Begin();
        Dictionary<string, string> variables = LoaderVariables();
        variables.Remove(missing);
        t.Use(FakeEnvironment.Create(home: root, variables: variables));

        LoaderHandshake.Read().Should().BeNull();
    }

    [Fact]
    public void Read_WithTheLoaderVariables_ExposesThem()
    {
        using TestLayer t = Begin();
        t.Use(FakeEnvironment.Create(home: root, variables: LoaderVariables()));

        LoaderHandshake handshake = LoaderHandshake.Read()!;

        handshake.Should().NotBeNull();
        handshake.InstallRoot.Should().Be(root);
        handshake.LoaderVersion.Should().Be(LoaderVersion);
        handshake.VersionDirectory.Should().Be(versionDirectory);
    }

    [Fact]
    public void RecordStarted_WritesTheStartedMarkerInTheVersionFolder()
    {
        using TestLayer t = Begin();
        t.Use(FakeEnvironment.Create(home: root, variables: LoaderVariables()));

        LoaderHandshake.Read()!.RecordStarted();

        ServiceLookup.Get<IFileReader>().Exists(Path.Combine(versionDirectory, LoaderProtocol.StartedMarker)).Should().BeTrue();
    }

    // The test's layer over the real services, with a fresh temporary install root holding a version folder.
    private TestLayer Begin()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        root = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-handshake-");
        versionDirectory = Path.Combine(root, LoaderProtocol.VersionsDirectory, "0.1.200-pre-release+bbbbbbb");
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(versionDirectory);
        return t;
    }

    private Dictionary<string, string> LoaderVariables() => new(System.StringComparer.Ordinal)
    {
        [LoaderProtocol.EnvInstallRoot] = root,
        [LoaderProtocol.EnvLoaderPath] = Path.Combine(root, "denice"),
        [LoaderProtocol.EnvLoaderVersion] = LoaderVersion,
        [LoaderProtocol.EnvVersionDirectory] = versionDirectory,
    };
}
