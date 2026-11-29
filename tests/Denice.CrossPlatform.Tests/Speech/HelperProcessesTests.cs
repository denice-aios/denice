// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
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
        Installation installed = Installed();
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
        Installation installed = Installed();
        ArgumentException refused = Assert.Throws<ArgumentException>(() => installed.Helpers.Start(helper, []));
        Assert.Contains("not one of DENICE's bundled helpers", refused.Message, StringComparison.Ordinal);
        Assert.Empty(installed.Launched);
    }

    [Fact]
    public void Start_ABundledHelperThatIsNotInstalled_IsRefused()
    {
        ISystemServices services = SystemServicesBuilder.Fake().Build();
        string directory = services.FileSystem.GetDirectoryWriter().CreateTempSubdirectory("helpers-");
        int launches = 0;
        IPlatformHelperProcesses helpers = LinuxHelperProcesses.Create(directory, services.FileSystem, (_, _) =>
        {
            launches++;
            return FakeHelper.Create();
        });
        _ = Assert.Throws<FileNotFoundException>(() => helpers.Start("denice-speech", []));
        Assert.Equal(0, launches);
    }

    [Fact]
    public void Start_WithANullNameOrArgument_IsRefused()
    {
        Installation installed = Installed();
        _ = Assert.Throws<ArgumentNullException>(() => installed.Helpers.Start(null!, []));
        _ = Assert.Throws<ArgumentNullException>(() => installed.Helpers.Start("denice-speech", null!));
        _ = Assert.Throws<ArgumentException>(() => installed.Helpers.Start("denice-speech", [null!]));
        Assert.Empty(installed.Launched);
    }

    [Fact]
    public void Create_RequiresADirectoryFileSystemAndLauncher()
    {
        ISystemServices services = SystemServicesBuilder.Fake().Build();
        _ = Assert.Throws<ArgumentException>(() => LinuxHelperProcesses.Create(string.Empty, services.FileSystem, (_, _) => FakeHelper.Create()));
        _ = Assert.Throws<ArgumentNullException>(() => LinuxHelperProcesses.Create("helpers", null!, (_, _) => FakeHelper.Create()));
        _ = Assert.Throws<ArgumentNullException>(() => LinuxHelperProcesses.Create("helpers", services.FileSystem, null!));
    }

    private static Installation Installed()
    {
        ISystemServices services = SystemServicesBuilder.Fake().Build();
        string directory = services.FileSystem.GetDirectoryWriter().CreateTempSubdirectory("helpers-");
        services.FileSystem.GetFileWriter().WriteAllText(Path.Combine(directory, "denice-speech"), "#!/bin/sh\n");
        var launched = new List<Launch>();
        IPlatformHelperProcesses helpers = LinuxHelperProcesses.Create(directory, services.FileSystem, (path, arguments) =>
        {
            launched.Add(new Launch(path, [.. arguments]));
            return FakeHelper.Create();
        });
        return new Installation(helpers, directory, launched);
    }

    /// <summary>One launch the helper starter asked for.</summary>
    private sealed record Launch(string Path, string[] Arguments);

    /// <summary>A helper directory holding denice-speech, its starter, and the launches it asked for.</summary>
    private sealed record Installation(IPlatformHelperProcesses Helpers, string Directory, List<Launch> Launched);

    /// <summary>A helper that never ran.</summary>
    private sealed class FakeHelper : IHelperProcess
    {
        private FakeHelper()
        {
        }

        public Stream Input { get; } = new MemoryStream();

        public Stream Output { get; } = new MemoryStream();

        public int? ExitCode => 0;

        public void Kill()
        {
        }

        public void Dispose()
        {
            Input.Dispose();
            Output.Dispose();
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1859", Justification = "A contract implementation is handed out only as its interface (DN0005).")]
        internal static IHelperProcess Create() => new FakeHelper();
    }
}
