// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using Denice.Tests.Shared;
using Denice.Updates;
using FluentAssertions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Denice.Runtime.Tests;

/// <summary>
/// The long-running host (D6) through <c>Program.Run</c>, with a long-running command only these tests register (Denice
/// ships none yet): it runs alongside the update checks of the production composition, its own exit code wins when it
/// ends first, the session ends with the restart exit code when a newer version is ready, and a one-shot command is
/// unchanged (D5). The disk is simulated, the home is a temporary folder (never the user's), the clock is fake, and no run
/// has a loader, so no check reaches the network; the checks themselves against a fake GitHub, through to an installed
/// newer version, are proven in Denice.Tests (UpdateServiceTests, TheHost_*).
/// </summary>
public sealed class LongRunningCliTests
{
    private const string CommandName = "test-long-running";

    private static readonly TimeSpan SixHours = TimeSpan.FromHours(6);

    private readonly FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 17, 9, 0, 0, TimeSpan.Zero));
    private readonly Channel<TimeSpan> timers = Channel.CreateUnbounded<TimeSpan>();
    private readonly RecordingConsole console = new();
    private readonly LongRunningTestCommand command = new();

    [Fact]
    public async Task ALongRunningCommand_RunsOnThroughTheIntervalChecks()
    {
        using TestLayer t = Begin();
        Task<int> run = Run(host: null);
        await command.Started;

        for (int interval = 0; interval < 3; interval++)
        {
            (await ObservedClock.NextTimerAsync(timers.Reader, run)).Should().Be(SixHours);
            clock.Advance(SixHours);
        }

        (await ObservedClock.NextTimerAsync(timers.Reader, run)).Should().Be(SixHours, "each check found nothing to restart into, so the checks go on");
        command.IsRunning.Should().BeTrue();
        command.Finish(0);
        (await run).Should().Be(0);
    }

    [Fact]
    public async Task ALongRunningCommand_EndingOnItsOwn_ExitsWithItsCode_AndTheChecksStop()
    {
        using TestLayer t = Begin();
        Task<int> run = Run(host: null);
        (await ObservedClock.NextTimerAsync(timers.Reader, run)).Should().Be(SixHours);

        command.Finish(7);

        (await run).Should().Be(7);
        command.WasStopped.Should().BeFalse();
        clock.Advance(SixHours);
        (await ObservedClock.NextTimerAsync(timers.Reader, Task.CompletedTask)).Should().BeNull("no check waits once the command has ended");
    }

    [Fact]
    public async Task ALongRunningCommand_IsStoppedWhenANewerVersionIsReady_AndTheSessionExitsWithTheRestartCode()
    {
        using TestLayer t = Begin();
        Task<int> run = Run(() => new LongRunningHost(async ct =>
        {
            await command.Started.ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new NewerVersionReady("0.1.300-pre-release+ccccccc");
        }));

        (await run).Should().Be(LoaderProtocol.ExitRestartIntoNewerVersion).And.Be(75);
        command.WasStopped.Should().BeTrue();
    }

    [Fact]
    public async Task AOneShotCommand_IsUnchanged_AndNeverRunsTheHost()
    {
        using TestLayer t = Begin();
        bool hosted = false;
        var program = new Program(["version"], [TestCommand()], () =>
        {
            hosted = true;
            return new LongRunningHost(_ => Task.FromResult<NewerVersionReady?>(new NewerVersionReady("0.1.300-pre-release+ccccccc")));
        });

        int exitCode = await program.Run();

        exitCode.Should().Be(0);
        console.Output.Should().Contain("SemVer:");
        hosted.Should().BeFalse();
        command.Started.IsCompleted.Should().BeFalse();
    }

    private Task<int> Run(Func<LongRunningHost>? host) =>
        new Program([CommandName], [TestCommand()], host).Run();

    // The test's layer: the real services over a simulated disk, with a temporary home (never the user's), the observed
    // fake clock and the recorded console.
    private TestLayer Begin()
    {
        TestLayer t = TestLookup.Begin(Unfaked.Production);
        t.SimulateFileSystem();
        string home = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-long-running-");
        t.Use(FakeEnvironment.Create(
                home: home,
                variables: new Dictionary<string, string>(StringComparer.Ordinal) { ["LOCALAPPDATA"] = home }))
            .Use<TimeProvider>(ObservedClock.Create(clock, timers.Writer))
            .Use(console.Console);
        ServiceLookup.Get<IDirectoryWriter>().CreateDirectory(home);
        return t;
    }

    private LongRunningCommand TestCommand() =>
        new(new Command(CommandName, "Test only: runs until the test ends it."), (_, ct) => command.RunAsync(ct));
}
