// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Denice.Build.Slots;
using Xunit;

namespace Denice.Analyzers.Tests;

// The build slots (eng/build-slots/BuildSlots.cs): a counting semaphore the build takes before anything else. The logic is
// tested with fake files, processes and wait, so nothing waits on a clock; the real slot files and processes
// are tested apart.
public sealed class BuildSlotsTests
{
    private const int Me = 500;
    private const string EntryProcess = "/usr/local/share/dotnet/sdk/10.0.400/dotnet.dll build Denice.slnx";
    private const string WorkerNode = "/usr/local/share/dotnet/dotnet /usr/local/share/dotnet/sdk/10.0.400/MSBuild.dll /noautoresponse /nologo /nodemode:1 /nodeReuse:true /low:false";

    [Theory]
    [InlineData("/nodemode:1")]
    [InlineData("-nodemode:2")]
    [InlineData("--nodeMode:8")]
    [InlineData("\"/nodemode:1\"")]
    public void A_worker_node_takes_no_slot(string nodeMode)
    {
        var files = new FakeSlotFiles(1);
        var result = Slots(files).Take("C:\\dotnet\\dotnet.exe \"C:\\dotnet\\sdk\\10.0.400\\MSBuild.dll\" /nologo " + nodeMode, Me, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.WorkerNode, result.Outcome);
        Assert.Empty(files.Taken);
    }

    [Fact]
    public void Another_project_of_a_build_whose_process_has_settled_its_slot_takes_none()
    {
        var files = new FakeSlotFiles(2);
        var result = Slots(files).Take(EntryProcess, Me, processSettled: true);

        Assert.Equal(BuildSlots.Outcome.AlreadySettled, result.Outcome);
        Assert.Empty(files.Taken);
    }

    [Fact]
    public void No_count_file_means_no_limit()
    {
        var files = new FakeSlotFiles(count: null);
        var result = Slots(files).Take(EntryProcess, Me, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.Unlimited, result.Outcome);
        Assert.Null(result.Slot);
        Assert.Empty(files.Taken);
    }

    [Fact]
    public void A_free_slot_is_taken_and_its_holder_recorded()
    {
        var files = new FakeSlotFiles(1);
        var result = Slots(files).Take(EntryProcess, Me, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.Taken, result.Outcome);
        Assert.Equal(0, result.SlotIndex);
        Assert.NotNull(result.Slot);
        Assert.Equal([0], files.Held);
        Assert.Equal(Me, files.ReadHolder(0));
    }

    [Fact]
    public void The_count_file_sets_the_number_of_slots()
    {
        var files = new FakeSlotFiles(3);
        files.HoldElsewhere(0, holder: 7001);
        files.HoldElsewhere(1, holder: 7002);
        var result = Slots(files).Take(EntryProcess, Me, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.Taken, result.Outcome);
        Assert.Equal(2, result.SlotIndex);
    }

    [Fact]
    public void With_every_slot_in_use_it_waits_says_so_every_ten_polls_and_takes_the_first_one_freed()
    {
        var files = new FakeSlotFiles(2);
        files.HoldElsewhere(0, holder: 7001);
        files.HoldElsewhere(1, holder: 7002);
        var wait = new FakeWait(onPoll: poll =>
        {
            if (poll == 25)
            {
                files.Release(1);
            }
        });
        var said = new List<string>();
        var result = new BuildSlots(files, new FakeProcesses(), wait, said.Add).Take(EntryProcess, Me, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.Taken, result.Outcome);
        Assert.Equal(1, result.SlotIndex);
        Assert.Equal(25, wait.Polls);
        Assert.Equal(Enumerable.Repeat("Waiting for a build slot (2 in use)", 3), said);
        Assert.Equal(Me, files.ReadHolder(1));
    }

    [Fact]
    public void A_slot_frees_when_its_holder_lets_go()
    {
        var files = new FakeSlotFiles(1);
        var first = Slots(files).Take(EntryProcess, Me, processSettled: false);
        first.Slot!.Dispose();
        var second = Slots(files).Take(EntryProcess, Me + 1, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.Taken, second.Outcome);
        Assert.Equal(0, second.SlotIndex);
    }

    [Fact]
    public void A_cancelled_build_stops_waiting()
    {
        var files = new FakeSlotFiles(1);
        files.HoldElsewhere(0, holder: 7001);
        var wait = new FakeWait(onPoll: _ => { }, cancelAfter: 3);
        var result = new BuildSlots(files, new FakeProcesses(), wait, _ => { }).Take(EntryProcess, Me, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.Cancelled, result.Outcome);
        Assert.Equal(3, wait.Polls);
        Assert.Equal([0], files.Held);
    }

    [Fact]
    public void A_build_started_under_a_slot_holder_runs_inside_its_slot()
    {
        // 7001 holds slot 0; it ran a shell (600), which runs this build (Me): a build's own Exec of `dotnet build`.
        var files = new FakeSlotFiles(1);
        files.HoldElsewhere(0, holder: 7001);
        var processes = new FakeProcesses((Me, 600, EntryProcess), (600, 7001, "/bin/sh -c dotnet build"), (7001, 1, EntryProcess));
        var wait = new FakeWait(onPoll: _ => { });
        var result = new BuildSlots(files, processes, wait, _ => { }).Take(EntryProcess, Me, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.Nested, result.Outcome);
        Assert.Equal(0, wait.Polls);
        Assert.Equal([0], files.Held);
    }

    [Fact]
    public void A_build_started_by_a_reused_worker_node_runs_inside_the_slot_of_the_build_it_works_for()
    {
        // 7001 holds slot 0; MSBuild reused worker node 800 (no longer anyone's child) for it, and the node's Exec started
        // a shell (600), which runs this build (Me).
        var files = new FakeSlotFiles(1);
        files.HoldElsewhere(0, holder: 7001);
        var processes = new FakeProcesses((Me, 600, EntryProcess), (600, 800, "/bin/sh -c dotnet build"), (800, 1, WorkerNode), (7001, 1, EntryProcess));
        var wait = new FakeWait(onPoll: _ => { });
        var result = new BuildSlots(files, processes, wait, _ => { }).Take(EntryProcess, Me, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.Nested, result.Outcome);
        Assert.Equal(0, wait.Polls);
    }

    [Fact]
    public void A_stale_record_of_an_ancestor_whose_slot_is_free_does_not_count()
    {
        var files = new FakeSlotFiles(1);
        files.WriteHolder(0, 600);
        var processes = new FakeProcesses((Me, 600, EntryProcess), (600, 1, "/bin/zsh"));
        var result = Slots(files, processes).Take(EntryProcess, Me, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.Taken, result.Outcome);
        Assert.Equal(Me, files.ReadHolder(0));
    }

    [Fact]
    public void A_holder_that_is_not_an_ancestor_is_waited_for()
    {
        var files = new FakeSlotFiles(1);
        files.HoldElsewhere(0, holder: 7001);
        var processes = new FakeProcesses((Me, 600, EntryProcess), (600, 1, "/bin/zsh"), (7001, 1, EntryProcess));
        var wait = new FakeWait(onPoll: poll =>
        {
            if (poll == 2)
            {
                files.Release(0);
            }
        });
        var result = new BuildSlots(files, processes, wait, _ => { }).Take(EntryProcess, Me, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.Taken, result.Outcome);
        Assert.Equal(2, wait.Polls);
    }

    [Fact]
    public void A_loop_in_the_process_parents_ends_the_ancestor_walk()
    {
        var files = new FakeSlotFiles(1);
        files.HoldElsewhere(0, holder: 7001);
        var processes = new FakeProcesses((Me, 600, EntryProcess), (600, 601, "/bin/sh"), (601, 600, "/bin/sh"));
        var wait = new FakeWait(onPoll: _ => files.Release(0));
        var result = new BuildSlots(files, processes, wait, _ => { }).Take(EntryProcess, Me, processSettled: false);

        Assert.Equal(BuildSlots.Outcome.Taken, result.Outcome);
    }

    [Fact]
    public void The_slot_files_lock_each_slot_exclusively_until_the_lock_is_released()
    {
        using var directory = new ScratchDirectory();
        var files = new BuildSlots.Files(directory.Path);

        using (var held = files.TryTake(0))
        {
            Assert.NotNull(held);
            Assert.Null(files.TryTake(0));
            using var other = files.TryTake(1);
            Assert.NotNull(other);
        }

        using var again = files.TryTake(0);
        Assert.NotNull(again);
    }

    [Fact]
    public void The_slot_files_read_the_count_and_record_the_holder()
    {
        using var directory = new ScratchDirectory();
        var files = new BuildSlots.Files(directory.Path);

        Assert.Null(files.ReadCount());
        Assert.Null(files.ReadHolder(0));

        Directory.CreateDirectory(directory.Path);
        File.WriteAllText(Path.Combine(directory.Path, "count"), "2\n");
        files.WriteHolder(0, 4242);

        Assert.Equal(2, files.ReadCount());
        Assert.Equal(4242, files.ReadHolder(0));
    }

    [Fact]
    public void The_holder_file_is_written_while_another_build_reads_it_and_read_while_another_writes_it()
    {
        using var directory = new ScratchDirectory();
        var files = new BuildSlots.Files(directory.Path);
        Directory.CreateDirectory(directory.Path);
        files.WriteHolder(0, 4242);

        using (files.OpenHolder(0, FileMode.Open, FileAccess.Read))
        {
            files.WriteHolder(0, 4343);
        }

        using (files.OpenHolder(0, FileMode.Open, FileAccess.Write))
        {
            Assert.Equal(4343, files.ReadHolder(0));
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("two")]
    [InlineData("")]
    public void A_count_file_that_is_not_a_whole_number_of_at_least_one_fails_the_build(string text)
    {
        using var directory = new ScratchDirectory();
        Directory.CreateDirectory(directory.Path);
        File.WriteAllText(Path.Combine(directory.Path, "count"), text);

        var error = Assert.Throws<InvalidDataException>(() => new BuildSlots.Files(directory.Path).ReadCount());
        Assert.Contains("eng/devsetup.sh install", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_processes_name_this_process_as_its_child_s_parent_with_the_child_s_command_line()
    {
        // sort reads its input until it ends, so the child lives until the test closes its input; sort is on every OS.
        using var child = Process.Start(new ProcessStartInfo("sort") { RedirectStandardInput = true, UseShellExecute = false })!;
        try
        {
            var processes = new BuildSlots.Processes().Read();
            using var current = Process.GetCurrentProcess();

            Assert.True(processes.TryGetValue(child.Id, out var entry), "the child is not in the process table");
            Assert.Equal(current.Id, entry!.Parent);
            Assert.Contains("sort", entry.CommandLine, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            child.StandardInput.Close();
            child.WaitForExit();
        }
    }

    [Fact]
    public void The_processes_parse_pid_parent_and_command_lines()
    {
        var processes = BuildSlots.Processes.Parse("  1     0 /sbin/launchd\n 812   1   dotnet  build  x.sln \r\nnot a line\n 9 812\n");

        Assert.Equal([1, 9, 812], processes.Keys.Order());
        Assert.Equal((0, "/sbin/launchd"), (processes[1].Parent, processes[1].CommandLine));
        Assert.Equal((1, "dotnet  build  x.sln"), (processes[812].Parent, processes[812].CommandLine));
        Assert.Equal((812, string.Empty), (processes[9].Parent, processes[9].CommandLine));
    }

    [Fact]
    public void A_cancelled_real_wait_returns_at_once()
    {
        using var wait = new BuildSlots.Wait();
        wait.Cancel();

        Assert.False(wait.Poll());
    }

    private static BuildSlots Slots(FakeSlotFiles files, FakeProcesses? processes = null) =>
        new(files, processes ?? new FakeProcesses(), new FakeWait(onPoll: _ => throw new InvalidOperationException("waited")), _ => { });

    private sealed class FakeSlotFiles(int? count) : BuildSlots.IFiles
    {
        private readonly HashSet<int> _held = [];
        private readonly Dictionary<int, int> _holders = [];

        public List<int> Taken { get; } = [];

        public IEnumerable<int> Held => _held.Order();

        public int? ReadCount() => count;

        public IDisposable? TryTake(int index)
        {
            if (!_held.Add(index))
            {
                return null;
            }

            Taken.Add(index);
            return new Releaser(() => _held.Remove(index));
        }

        public int? ReadHolder(int index) => _holders.TryGetValue(index, out var holder) ? holder : null;

        public void WriteHolder(int index, int processId) => _holders[index] = processId;

        public void HoldElsewhere(int index, int holder)
        {
            _held.Add(index);
            _holders[index] = holder;
        }

        public void Release(int index) => _held.Remove(index);

        private sealed class Releaser(Action release) : IDisposable
        {
            public void Dispose() => release();
        }
    }

    private sealed class FakeProcesses(params (int Id, int Parent, string CommandLine)[] processes) : BuildSlots.IProcesses
    {
        public IReadOnlyDictionary<int, BuildSlots.ProcessEntry> Read() =>
            processes.ToDictionary(process => process.Id, process => new BuildSlots.ProcessEntry(process.Parent, process.CommandLine));
    }

    private sealed class FakeWait(Action<int> onPoll, int cancelAfter = int.MaxValue) : BuildSlots.IWait
    {
        public int Polls { get; private set; }

        public bool Poll()
        {
            Polls++;
            onPoll(Polls);
            return Polls < cancelAfter;
        }
    }

    private sealed class ScratchDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "denice-build-slots-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
