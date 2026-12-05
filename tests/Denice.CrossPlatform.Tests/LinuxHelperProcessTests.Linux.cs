// Copyright (c) Denice.ai. All rights reserved.

using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Linux.Helpers;
using Denice.TestHelpers;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>The Linux helper process itself: piped standard input and output, the exit code, and kill (Linux legs only).</summary>
public sealed class LinuxHelperProcessTests
{
    [Fact]
    public async Task Start_PipesStandardInputToStandardOutputAndReportsTheExitCode()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        using IHelperProcess cat = ServiceLookup.Get<HelperProcessMaker>()("/bin/cat", []);
        Assert.Null(cat.ExitCode);
        await cat.Input.WriteAsync(Encoding.ASCII.GetBytes("pcm and words\n"));
        await cat.Input.FlushAsync();
        cat.Input.Close();
        using var output = new MemoryStream();
        await cat.Output.CopyToAsync(output).WaitAsync(TimeSpan.FromSeconds(30), clock);
        Assert.Equal("pcm and words\n", Encoding.ASCII.GetString(output.ToArray()));
        Assert.Equal(0, await ExitAsync(cat, clock));
    }

    [Fact]
    public async Task Kill_EndsTheHelperAndDisposeIsSafeAfterwards()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        IHelperProcess cat = ServiceLookup.Get<HelperProcessMaker>()("/bin/cat", []);
        cat.Kill();
        Assert.NotNull(await ExitAsync(cat, clock));
        cat.Kill();
        cat.Dispose();
    }

    [Fact]
    public void Start_ForAnInstallation_RefusesEveryHelperThatIsNotInstalled()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production);
        string installation = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("installation-");
        IEnvironment real = ServiceLookup.Get<IEnvironment>();
        t.Use(FakeEnvironment.Create(real.GetHomeDirectory(), tempDirectory: real.GetTempDirectory(), baseDirectory: installation));
        IPlatformHelperProcesses helpers = ServiceLookup.Get<IPlatformHelperProcesses>();
        FileNotFoundException missing = Assert.Throws<FileNotFoundException>(() => helpers.Start("denice-speech", []));
        Assert.Equal(Path.Combine(installation, LinuxHelperProcesses.DirectoryName, "denice-speech"), missing.FileName);
        _ = Assert.Throws<ArgumentException>(() => helpers.Start("cat", []));
    }

    private static async Task<int?> ExitAsync(IHelperProcess helper, TimeProvider clock)
    {
        long started = clock.GetTimestamp();
        while (helper.ExitCode is null && clock.GetElapsedTime(started) < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), clock).ConfigureAwait(false);
        }

        return helper.ExitCode;
    }
}
