// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.Tests;

/// <summary>
/// Denice's per-user data folder (<see cref="IUserDataFolder"/>, moved from <c>SettingsFile.ResolveFolder</c> and
/// <c>AtomicTextFile</c>), where <c>settings.yaml</c> lives: Windows <c>%LOCALAPPDATA%\Denice\</c>, macOS
/// <c>~/Library/Application Support/Denice/</c>, Linux <c>~/.config/denice/</c>. The real platform this test runs on
/// must report its own OS's folder — told apart without an OS branch by the platform's code-signature format, the one
/// per-OS value that already distinguishes all three — and the resolution of every OS's folder runs on every OS through
/// the simulated platform. A file is written there whole in one step through the owned file services.
/// </summary>
public sealed class UserDataFolderTests : IDisposable
{
    private const string LocalAppData = "LOCALAPPDATA";

    private static readonly FrozenDictionary<CodeSignatureFormat, UserDataFolder> FolderByOs = new Dictionary<CodeSignatureFormat, UserDataFolder>
    {
        [CodeSignatureFormat.Authenticode] = new UserDataFolder(LocalAppData, "Denice"),
        [CodeSignatureFormat.AppleCodeSignature] = new UserDataFolder(null, Path.Combine("Library", "Application Support", "Denice")),
        [CodeSignatureFormat.None] = new UserDataFolder(null, Path.Combine(".config", "denice")),
    }.ToFrozenDictionary();

    private string? home;
    private string? localAppData;

    [Fact]
    public void TheRealPlatform_ReportsItsOwnOperatingSystemsFolder()
    {
        // The test process's own layer points the user data folder at an in-memory one, so ask production itself.
        IPlatformFileSystem platform = ServiceLookup.Process.Production<IPlatformFileSystem>();

        platform.UserDataFolder.Should().Be(FolderByOs[platform.CodeSignatureFormat]);
    }

    [Theory]
    [InlineData(CodeSignatureFormat.Authenticode)]
    [InlineData(CodeSignatureFormat.AppleCodeSignature)]
    [InlineData(CodeSignatureFormat.None)]
    public void EveryOperatingSystemsFolder_ResolvesFromItsBase(CodeSignatureFormat os)
    {
        using TestLayer t = Begin();
        UserDataFolder folder = FolderByOs[os];
        string expectedBase = folder.EnvironmentVariable is null ? home! : localAppData!;
        Simulate(t, folder, localAppData);

        ServiceLookup.Get<IUserDataFolder>().Path.Should().Be(Path.Combine(expectedBase, folder.RelativePath));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relative")]
    public void AVariableBase_ThatIsNotAnAbsolutePath_IsRefused(string? value)
    {
        using TestLayer t = Begin();
        Simulate(t, FolderByOs[CodeSignatureFormat.Authenticode], value);

        Action act = () => _ = ServiceLookup.Get<IUserDataFolder>().Path;

        act.Should().Throw<InvalidOperationException>().WithMessage("*LOCALAPPDATA*not set to an absolute path*");
    }

    [Fact]
    public void AFakePlatform_WithNoFolderSimulated_SaysHowToSimulateOne()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Fail);
        t.FakeFileSystem();

        Func<UserDataFolder> act = () => ServiceLookup.Get<IPlatformFileSystem>().UserDataFolder;

        act.Should().Throw<InvalidOperationException>().WithMessage("*SimulateUserDataFolder*");
    }

    [Fact]
    public void WriteTextAtomically_CreatesTheFolder_AndLeavesOnlyTheFile()
    {
        using TestLayer t = Begin();
        Simulate(t, FolderByOs[CodeSignatureFormat.None], localAppData);
        IUserDataFolder folder = ServiceLookup.Get<IUserDataFolder>();

        folder.WriteTextAtomically(Path.Combine("nested", "file.txt"), "first");
        folder.WriteTextAtomically(Path.Combine("nested", "file.txt"), "second");

        string nested = Path.Combine(folder.Path, "nested");
        ServiceLookup.Get<IFileReader>().ReadAllText(Path.Combine(nested, "file.txt")).Should().Be("second");
        ServiceLookup.Get<IDirectoryEnumerator>().EnumerateChildren(nested).Should().ContainSingle();
    }

    public void Dispose()
    {
        IDirectoryWriter writer = ServiceLookup.Get<IDirectoryWriter>();
        foreach (string? folder in new[] { home, localAppData })
        {
            if (folder is not null)
            {
                writer.DeleteDirectory(folder, recursive: true);
            }
        }
    }

    // The test's layer over the real services, with a temporary home and a separate temporary LOCALAPPDATA folder.
    private TestLayer Begin()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        home = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-settings-home-");
        localAppData = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-settings-appdata-");
        return t;
    }

    // Simulates the given OS's folder over the real file system, with the temporary home and the given LOCALAPPDATA value.
    private void Simulate(TestLayer t, UserDataFolder folder, string? localAppDataValue)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        if (localAppDataValue is not null)
        {
            variables[LocalAppData] = localAppDataValue;
        }

        t.Use(FakeEnvironment.Create(home: home!, variables: variables));
        t.SimulateFileSystem().SimulateUserDataFolder(folder);
    }
}
