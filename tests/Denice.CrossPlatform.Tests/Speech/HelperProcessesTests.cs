// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Helpers;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>IPlatformHelperProcesses on Linux: only DENICE's own bundled helpers, by name, from the installation's helper directory.</summary>
public sealed class HelperProcessesTests
{
    private static readonly string[] SpeechArguments = ["--voices", "a b"];

    [Fact]
    public void Start_ABundledInstalledHelper_LaunchesItFromTheHelperDirectoryWithItsArguments()
    {
        using Installation installed = Installed();
        using IHelperProcess process = installed.Helpers.Start("denice-speech", SpeechArguments);
        Launch launch = Assert.Single(installed.Launched);
        Assert.Equal(Path.Combine(installed.Directory, "denice-speech"), launch.Path);
        Assert.Equal(SpeechArguments, launch.Arguments);
        Assert.Equal(["denice-speech"], LinuxHelperProcesses.Bundled);
    }

    [Theory]
    [InlineData("sh")]
    [InlineData("/bin/sh")]
    [InlineData("../denice-speech")]
    [InlineData("helpers/denice-speech")]
    [InlineData("denice-speech/../../../bin/sh")]
    [InlineData("Denice-Speech")]
    [InlineData("denice-speech ")]
    [InlineData("")]
    public void Start_AnyOtherName_IsRefusedAndNothingStarts(string helper)
    {
        using Installation installed = Installed();
        ArgumentException refused = Assert.Throws<ArgumentException>(() => installed.Helpers.Start(helper, []));
        Assert.Contains("not one of DENICE's bundled helpers", refused.Message, StringComparison.Ordinal);
        Assert.Empty(installed.Launched);
    }

    [Fact]
    public void Start_ABundledHelperThatIsNotInstalled_IsRefused()
    {
        using TestLayer layer = Begin();
        int launches = 0;
        _ = layer.Use<HelperProcessMaker>((_, _) =>
        {
            launches++;
            return ExitedHelperProcess.Create();
        });
        var helpers = new LinuxHelperProcesses();
        _ = Assert.Throws<FileNotFoundException>(() => helpers.Start("denice-speech", []));
        Assert.Equal(0, launches);
    }

    [Fact]
    public void Start_WithANullNameOrArgument_IsRefused()
    {
        using Installation installed = Installed();
        _ = Assert.Throws<ArgumentNullException>(() => installed.Helpers.Start(null!, []));
        _ = Assert.Throws<ArgumentNullException>(() => installed.Helpers.Start("denice-speech", null!));
        _ = Assert.Throws<ArgumentException>(() => installed.Helpers.Start("denice-speech", [null!]));
        Assert.Empty(installed.Launched);
    }

    /// <summary>
    /// Begins a layer over an empty in-memory file system whose installation (the base directory) is a fresh directory,
    /// so its helper directory holds nothing until the test writes a helper there.
    /// </summary>
    private static TestLayer Begin()
    {
        TestLayer layer = TestLookup.Begin(Unfaked.Fail);
        _ = layer.FakeFileSystem();
        string installation = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("installation-");
        return layer.Use(FakeEnvironment.Create(installation, baseDirectory: installation));
    }

    /// <summary>Begins the test's layer with denice-speech installed in the helper directory and a starter that records each launch.</summary>
    private static Installation Installed()
    {
        TestLayer layer = Begin();
        string directory = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), LinuxHelperProcesses.DirectoryName);
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(directory);
        ServiceLookup.Get<IFileWriter>().WriteAllText(Path.Combine(directory, "denice-speech"), "#!/bin/sh\n");
        var launched = new List<Launch>();
        _ = layer.Use<HelperProcessMaker>((path, arguments) =>
        {
            launched.Add(new Launch(path, [.. arguments]));
            return ExitedHelperProcess.Create();
        });
        return new Installation(layer, new LinuxHelperProcesses(), directory, launched);
    }

    /// <summary>One launch the helper starter asked for.</summary>
    private sealed record Launch(string Path, string[] Arguments);

    /// <summary>
    /// A helper directory holding denice-speech, its starter, and the launches it asked for, on the test's layer, which
    /// ends when it is disposed.
    /// </summary>
    private sealed record Installation(TestLayer Layer, IPlatformHelperProcesses Helpers, string Directory, List<Launch> Launched) : IDisposable
    {
        public void Dispose() => Layer.Dispose();
    }
}
