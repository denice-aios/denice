// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.IO;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.TestHelpers;
using FluentAssertions;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The genuine late turn's start through the real diagnostics checker (eng/check-diagnostics-log.sh, copied beside the tests),
/// run with the Mac's own bash after the run's fake host and its clock are gone: the owner, ready and THUMP lines the run
/// itself wrote, never a copy made by hand.
/// </summary>
public sealed partial class DesktopRunTests
{
    // The checker's bound: it reads a log of a few dozen lines.
    private static readonly TimeSpan CheckerTimeout = TimeSpan.FromSeconds(30);

    // The only lines the start does not write, fixed inputs: one passing diagnostics step and the run's shutdown.
    private static readonly string[] RunWithoutTheStart =
    [
        "diagnostics step line=1 turn=1 state=Passed start-ms=20000 end-ms=20001 command=\"end\"",
        "shutdown disposed=9 kept=0 failed=0 duration-ms=4",
    ];

    [Fact]
    public async Task TheRealCheckerPassesTheGenuineLateTurnsStart_AndRefusesEachLineChangedByOneFrame()
    {
        string[] log;
        using (var host = FakeDesktopHost.Begin(_clock))
        {
            _ = RunALateTurn(host, reducedMotion: false);
            log = [.. OwnerLines(host), .. _startupLines, .. RunWithoutTheStart];
        }

        // The fake host's layer is gone: the checker's folder, files, process and clock are the real platform's.
        using TestLayer real = TestLookup.BeginReal();
        string checker = Path.Combine(ServiceLookup.Get<IEnvironment>().GetBaseDirectory(), "check-diagnostics-log.sh");

        string online = log.Should().ContainSingle(line => line.StartsWith("startup owner online ", StringComparison.Ordinal), "the start goes online once").Subject;
        long released = (long)OwnerNumber(online, "boundary-frame");
        long scheduled = (long)OwnerNumber(online, "scheduled-frame");
        long received = (long)OwnerNumber(online, "lead-received");
        online.Should().Contain(" waited-for-turn=true ", "the run's turn came late, so its start waited for it");

        // The checker reads a log file (it refuses anything else), so each log is written into a folder of its own, removed
        // at the end.
        string folder = ServiceLookup.Get<IDirectoryWriter>().CreateTempSubdirectory("denice-late-turn-check-");
        try
        {
            FixtureChildProcess.ToolRun genuine = await CheckAsync(checker, folder, "genuine", log);
            genuine.ExitCode.Should().Be(0, $"the genuine late turn meets every rule of the checker: {genuine.Output}");
            genuine.Output.Should().BeEmpty("a passing log has no problem to name");

            // The same genuine lines, each changed in one place: the release a frame late or early, the last waiting cycle a
            // frame short, the lead one frame short of what it reports, and the wait's proof broken or missing.
            await RefusedAsync(checker, folder, "release-late", Changed(log, online, $" boundary-frame={released} ", $" boundary-frame={released + 1} "), $"the boundary frame {released + 1} is not the first frame after the last cycle that waited for the turn ({released})");
            await RefusedAsync(checker, folder, "release-early", Changed(log, online, $" boundary-frame={released} ", $" boundary-frame={released - 1} "), $"the boundary frame {released - 1} is not the first frame after the last cycle that waited for the turn ({released})");
            await RefusedAsync(checker, folder, "wait-short", Changed(log, online, $" waited-through-frame={released} ", $" waited-through-frame={released - 1} "), $"the boundary frame {released} is not the first frame after the last cycle that waited for the turn ({released - 1})");
            await RefusedAsync(checker, folder, "lead-short", Changed(log, online, $" lead-received={received} ", $" lead-received={received - 1} "), string.Create(CultureInfo.InvariantCulture, $"the scheduled boundary frame {scheduled} is {received} frames after the lead was heard from ({scheduled - received}), not the {received - 1} frames it received"));
            await RefusedAsync(checker, folder, "wait-broken", Changed(log, online, $" waited-through-frame={released} ", " waited-through-frame=invalid "), "the start waited for its turn with no unbroken run of cycles proving the wait (waited-through-frame=invalid)");
            await RefusedAsync(checker, folder, "wait-unnamed", Changed(log, online, " waited-for-turn=true ", " "), $"the start went online naming its wait for the turn incompletely: scheduled-frame={scheduled} waited-for-turn= waited-through-frame={released}");
        }
        finally
        {
            ServiceLookup.Get<IDirectoryWriter>().DeleteDirectory(folder, recursive: true);
        }
    }

    // The log with one text of its online line replaced; the text must be there exactly once.
    private static string[] Changed(string[] log, string online, string text, string replacement)
    {
        online.Split(text).Should().HaveCount(2, $"the online line names '{text.Trim()}' once");
        return [.. log.Select(line => ReferenceEquals(line, online) ? line.Replace(text, replacement, StringComparison.Ordinal) : line)];
    }

    // The checker must refuse the log with exactly this one problem.
    private static async Task RefusedAsync(string checker, string folder, string name, string[] log, string problem)
    {
        FixtureChildProcess.ToolRun refused = await CheckAsync(checker, folder, name, log).ConfigureAwait(false);
        refused.ExitCode.Should().Be(1, $"the checker refuses a log with {problem}");
        refused.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Should().Equal([problem], "that one change is the log's only problem");
    }

    // The real checker, run by bash within its bound on the log written as <name>.log in the folder.
    private static async Task<FixtureChildProcess.ToolRun> CheckAsync(string checker, string folder, string name, string[] log)
    {
        string path = Path.Combine(folder, name + ".log");
        await ServiceLookup.Get<IFileWriter>().WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(string.Join('\n', log) + "\n"), CancellationToken.None).ConfigureAwait(false);
        FixtureChildProcess.ToolRun run = await FixtureChildProcess.RunToolAsync("bash", [checker, path], CheckerTimeout).ConfigureAwait(false);
        run.Error.Should().BeEmpty("the checker runs without errors");
        return run;
    }
}
