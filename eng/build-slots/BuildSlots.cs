// Copyright (c) Denice.ai. All rights reserved.

// Build slots: a counting semaphore inside the build itself, so a machine runs at most N .NET builds at once
// (eng/build-slots/build-slots.targets). N comes from the machine's own count file, which eng/devsetup.sh and
// eng/devsetup.ps1 write; with no count file (CI) there is no limit. A slot is an OS file lock on slot-<i>.lock in the
// per-user build-slots folder, taken by the process that started the build and held until that process exits, so a
// killed build frees its slot by itself.
//
// One source file, two compilations: MSBuild's RoslynCodeTaskFactory compiles all of it into the inline task (one source
// file, so the logic's types are nested in BuildSlots), and Denice.Analyzers.Tests compiles it with
// DENICE_BUILD_SLOT_LOGIC_ONLY, which leaves out the MSBuild task class (the only part that needs MSBuild's assemblies),
// to test the logic with fakes.
#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Denice.Build.Slots
{
    /// <summary>Takes a build slot for the process that started a build.</summary>
    internal sealed class BuildSlots
    {
        /// <summary>The seconds between two tries for a slot.</summary>
        internal const int PollSeconds = 1;

        /// <summary>The tries between two "Waiting for a build slot" lines (about 10 seconds).</summary>
        internal const int PollsPerMessage = 10;

        private readonly IFiles _files;
        private readonly IProcesses _processes;
        private readonly IWait _wait;
        private readonly Action<string> _say;

        /// <summary>Initializes a new instance of the <see cref="BuildSlots"/> class.</summary>
        /// <param name="files">The machine's slot files.</param>
        /// <param name="processes">The machine's processes.</param>
        /// <param name="wait">The wait between tries.</param>
        /// <param name="say">Where the waiting lines go (the build log).</param>
        internal BuildSlots(IFiles files, IProcesses processes, IWait wait, Action<string> say)
        {
            _files = files;
            _processes = processes;
            _wait = wait;
            _say = say;
        }

        /// <summary>What happened when a build asked for a slot.</summary>
        internal enum Outcome
        {
            /// <summary>An MSBuild worker node (or task host, or server) process: only the process that started the build takes a slot.</summary>
            WorkerNode,

            /// <summary>This process already holds a slot or already found it runs nested (another project of the same build).</summary>
            AlreadySettled,

            /// <summary>No count file on this machine (CI): no limit.</summary>
            Unlimited,

            /// <summary>A build started, directly or not, by a process that holds a slot or by an MSBuild worker node: it runs inside the slot of the build that started it.</summary>
            Nested,

            /// <summary>A slot was taken; it is held until this process exits.</summary>
            Taken,

            /// <summary>The build was cancelled while it waited for a slot.</summary>
            Cancelled,
        }

        /// <summary>The machine's slot files: the count file, one lock file per slot, and the process id of each slot's holder.</summary>
        internal interface IFiles
        {
            /// <summary>Reads the machine's number of slots; null when the machine has no count file (no limit).</summary>
            /// <returns>The number of slots, or null.</returns>
            int? ReadCount();

            /// <summary>Takes slot <paramref name="index"/>'s lock without waiting.</summary>
            /// <param name="index">The slot, from 0.</param>
            /// <returns>The held lock, released when disposed or when this process exits; null when another holds it.</returns>
            IDisposable? TryTake(int index);

            /// <summary>Reads the process id last recorded as slot <paramref name="index"/>'s holder.</summary>
            /// <param name="index">The slot, from 0.</param>
            /// <returns>The process id, or null when none is recorded.</returns>
            int? ReadHolder(int index);

            /// <summary>Records <paramref name="processId"/> as slot <paramref name="index"/>'s holder.</summary>
            /// <param name="index">The slot, from 0.</param>
            /// <param name="processId">The holder.</param>
            void WriteHolder(int index, int processId);
        }

        /// <summary>The machine's processes, each with its parent and command line.</summary>
        internal interface IProcesses
        {
            /// <summary>Reads the running processes.</summary>
            /// <returns>Each process by its id.</returns>
            IReadOnlyDictionary<int, ProcessEntry> Read();
        }

        /// <summary>The wait between two tries for a slot.</summary>
        internal interface IWait
        {
            /// <summary>Waits one poll interval (<see cref="PollSeconds"/> seconds).</summary>
            /// <returns>False when the build was cancelled during the wait.</returns>
            bool Poll();
        }

        /// <summary>Takes a slot for this process, waiting for one when all are in use.</summary>
        /// <param name="commandLine">This process's command line (an MSBuild worker node's carries /nodemode).</param>
        /// <param name="processId">This process's id.</param>
        /// <param name="processSettled">Whether this process already holds a slot or already found it runs nested.</param>
        /// <returns>What happened, with the held lock when a slot was taken.</returns>
        internal Result Take(string commandLine, int processId, bool processSettled)
        {
            if (IsWorkerNode(commandLine))
            {
                return new Result(Outcome.WorkerNode, -1, null);
            }

            if (processSettled)
            {
                return new Result(Outcome.AlreadySettled, -1, null);
            }

            var count = _files.ReadCount();
            if (count is null)
            {
                return new Result(Outcome.Unlimited, -1, null);
            }

            if (IsInsideHolder(count.Value, processId))
            {
                return new Result(Outcome.Nested, -1, null);
            }

            var polls = 0;
            while (true)
            {
                for (var index = 0; index < count.Value; index++)
                {
                    var slot = _files.TryTake(index);
                    if (slot is not null)
                    {
                        _files.WriteHolder(index, processId);
                        return new Result(Outcome.Taken, index, slot);
                    }
                }

                if (polls % PollsPerMessage == 0)
                {
                    _say(string.Format(CultureInfo.InvariantCulture, "Waiting for a build slot ({0} in use)", count.Value));
                }

                if (!_wait.Poll())
                {
                    return new Result(Outcome.Cancelled, -1, null);
                }

                polls++;
            }
        }

        // MSBuild starts its worker nodes, task hosts and server with /nodemode:<n> (or -nodemode:<n>).
        private static bool IsWorkerNode(string commandLine)
        {
            foreach (var argument in commandLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (argument.Trim('"', '\'').TrimStart('-', '/').StartsWith("nodemode:", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        // Whether this build was started, directly or not, by a build (a build's own Exec of `dotnet build`, a test that
        // builds): it runs inside that build's slot, and waiting for a slot of its own could wait forever. Started by a
        // process that holds a slot, or by an MSBuild worker node, which works only for the build that started it, but is
        // not that build's child when MSBuild reuses it (node reuse). A recorded holder counts only while its slot's lock
        // is still held, so a stale record of a dead holder never does; with no slot held, nothing waits.
        private bool IsInsideHolder(int count, int processId)
        {
            var holders = new HashSet<int>();
            for (var index = 0; index < count; index++)
            {
                var holder = _files.ReadHolder(index);
                if (holder is null || holder.Value == processId)
                {
                    continue;
                }

                using var probe = _files.TryTake(index);
                if (probe is null)
                {
                    holders.Add(holder.Value);
                }
            }

            if (holders.Count == 0)
            {
                return false;
            }

            var processes = _processes.Read();
            var seen = new HashSet<int> { processId };
            var current = processId;
            while (processes.TryGetValue(current, out var entry) && seen.Add(entry.Parent))
            {
                if (holders.Contains(entry.Parent)
                    || (processes.TryGetValue(entry.Parent, out var parent) && IsWorkerNode(parent.CommandLine)))
                {
                    return true;
                }

                current = entry.Parent;
            }

            return false;
        }

        /// <summary>A running process: its parent and its command line.</summary>
        internal sealed class ProcessEntry
        {
            /// <summary>Initializes a new instance of the <see cref="ProcessEntry"/> class.</summary>
            /// <param name="parent">The parent process id.</param>
            /// <param name="commandLine">The command line.</param>
            internal ProcessEntry(int parent, string commandLine)
            {
                Parent = parent;
                CommandLine = commandLine;
            }

            /// <summary>Gets the parent process id.</summary>
            internal int Parent { get; }

            /// <summary>Gets the command line.</summary>
            internal string CommandLine { get; }
        }

        /// <summary>The result of asking for a slot.</summary>
        internal sealed class Result
        {
            /// <summary>Initializes a new instance of the <see cref="Result"/> class.</summary>
            /// <param name="outcome">What happened.</param>
            /// <param name="slotIndex">The slot taken, from 0, or -1.</param>
            /// <param name="slot">The held lock when a slot was taken.</param>
            internal Result(Outcome outcome, int slotIndex, IDisposable? slot)
            {
                Outcome = outcome;
                SlotIndex = slotIndex;
                Slot = slot;
            }

            /// <summary>Gets what happened.</summary>
            internal Outcome Outcome { get; }

            /// <summary>Gets the slot taken, from 0, or -1 when none was.</summary>
            internal int SlotIndex { get; }

            /// <summary>Gets the held lock when a slot was taken; the caller keeps it alive for the life of the process.</summary>
            internal IDisposable? Slot { get; }
        }

        /// <summary>The slot files in the per-user build-slots folder: count, slot-&lt;i&gt;.lock, slot-&lt;i&gt;.pid.</summary>
        internal sealed class Files : IFiles
        {
            private readonly string _directory;

            /// <summary>Initializes a new instance of the <see cref="Files"/> class.</summary>
            /// <param name="directory">The per-user build-slots folder.</param>
            internal Files(string directory) => _directory = directory;

            /// <inheritdoc/>
            public int? ReadCount()
            {
                var path = Path.Combine(_directory, "count");
                if (!File.Exists(path))
                {
                    return null;
                }

                var text = File.ReadAllText(path).Trim();
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1)
                {
                    throw new InvalidDataException(string.Format(
                        CultureInfo.InvariantCulture,
                        "The build slot count file {0} holds \"{1}\", not a whole number of at least 1. Run eng/devsetup.sh install (eng/devsetup.ps1 install on Windows) to write it again.",
                        path,
                        text));
                }

                return count;
            }

            /// <inheritdoc/>
            public IDisposable? TryTake(int index)
            {
                Directory.CreateDirectory(_directory);
                try
                {
                    // FileShare.None is an exclusive OS lock (flock on macOS and Linux, a sharing mode on Windows),
                    // released when the handle closes, which the OS does when the process exits however it ends.
                    return new FileStream(SlotPath(index, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException)
                {
                    return null;
                }
            }

            /// <inheritdoc/>
            public int? ReadHolder(int index)
            {
                try
                {
                    using var reader = new StreamReader(OpenHolder(index, FileMode.Open, FileAccess.Read));
                    return int.TryParse(reader.ReadToEnd().Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
                        ? processId
                        : null;
                }
                catch (IOException)
                {
                    // None recorded yet (FileNotFoundException), or unreadable at this moment: either way not this
                    // process's ancestor.
                    return null;
                }
            }

            /// <inheritdoc/>
            public void WriteHolder(int index, int processId)
            {
                using var writer = new StreamWriter(OpenHolder(index, FileMode.Create, FileAccess.Write));
                writer.Write(processId.ToString(CultureInfo.InvariantCulture));
            }

            /// <summary>Opens slot <paramref name="index"/>'s holder file, shared for reading and writing, so another
            /// build reading it never makes this build's write fail (Windows refuses a write to a file another process
            /// opened sharing only reading), and the other way round.</summary>
            /// <param name="index">The slot, from 0.</param>
            /// <param name="mode">How to open it.</param>
            /// <param name="access">Reading or writing.</param>
            /// <returns>The open file.</returns>
            internal FileStream OpenHolder(int index, FileMode mode, FileAccess access) =>
                new(SlotPath(index, "pid"), mode, access, FileShare.ReadWrite | FileShare.Delete);

            private string SlotPath(int index, string extension) =>
                Path.Combine(_directory, string.Format(CultureInfo.InvariantCulture, "slot-{0}.{1}", index, extension));
        }

        /// <summary>The machine's processes, from ps on macOS and Linux and from CIM on Windows.</summary>
        internal sealed class Processes : IProcesses
        {
            /// <inheritdoc/>
            public IReadOnlyDictionary<int, ProcessEntry> Read()
            {
                // The inline task compiles against netstandard, which has no OperatingSystem.IsWindows.
                var windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
                var start = new ProcessStartInfo
                {
                    FileName = windows ? "powershell.exe" : "ps",
                    Arguments = windows
                        ? "-NoProfile -NonInteractive -Command \"Get-CimInstance Win32_Process | ForEach-Object { '{0} {1} {2}' -f $_.ProcessId, $_.ParentProcessId, $_.CommandLine }\""
                        : "-A -o pid= -o ppid= -o args=",
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start " + start.FileName + " to read the processes.");
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                return Parse(output);
            }

            /// <summary>Parses "pid parent-pid command line" lines.</summary>
            /// <param name="output">The lines.</param>
            /// <returns>Each process by its id.</returns>
            internal static IReadOnlyDictionary<int, ProcessEntry> Parse(string output)
            {
                var processes = new Dictionary<int, ProcessEntry>();
                foreach (var line in output.Split('\n'))
                {
                    var fields = line.Trim().Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length >= 2
                        && int.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var processId)
                        && int.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var parent))
                    {
                        processes[processId] = new ProcessEntry(parent, fields.Length == 3 ? fields[2].Trim() : string.Empty);
                    }
                }

                return processes;
            }
        }

        /// <summary>The real wait between tries: <see cref="PollSeconds"/> seconds, ended early by cancellation.</summary>
        internal sealed class Wait : IWait, IDisposable
        {
            private readonly ManualResetEventSlim _cancelled = new(false);

            /// <inheritdoc/>
            public bool Poll() => !_cancelled.Wait(TimeSpan.FromSeconds(PollSeconds));

            /// <inheritdoc/>
            public void Dispose() => _cancelled.Dispose();

            /// <summary>Ends the wait: the build was cancelled.</summary>
            internal void Cancel() => _cancelled.Set();
        }
    }

#if !DENICE_BUILD_SLOT_LOGIC_ONLY
    /// <summary>The MSBuild task: takes a slot for the process that started the build (eng/build-slots/build-slots.targets).</summary>
    public sealed class DeniceTakeBuildSlot : Microsoft.Build.Utilities.Task, Microsoft.Build.Framework.ICancelableTask
    {
        // What this process settled, process-wide (every project of the build, whichever compilation of this task runs
        // it): the held lock, so kept alive, and its lock held, until the process exits; or that it runs nested, so the
        // other projects do not list the machine's processes again.
        private const string SettledKey = "Denice.BuildSlots.Settled";

        private readonly BuildSlots.Wait _wait = new BuildSlots.Wait();

        /// <summary>Gets or sets the per-user build-slots folder.</summary>
        [Microsoft.Build.Framework.Required]
        public string SlotDirectory { get; set; } = string.Empty;

        /// <inheritdoc/>
        public override bool Execute()
        {
            var domain = AppDomain.CurrentDomain;
            BuildSlots.Result result;
            try
            {
                using var current = Process.GetCurrentProcess();
                result = new BuildSlots(
                        new BuildSlots.Files(SlotDirectory),
                        new BuildSlots.Processes(),
                        _wait,
                        line => Log.LogMessage(Microsoft.Build.Framework.MessageImportance.High, line))
                    .Take(Environment.CommandLine, current.Id, domain.GetData(SettledKey) is not null);
            }
            catch (InvalidDataException exception)
            {
                Log.LogError(exception.Message);
                return false;
            }

            if (result.Outcome == BuildSlots.Outcome.Taken)
            {
                domain.SetData(SettledKey, result.Slot);
                Log.LogMessage(
                    Microsoft.Build.Framework.MessageImportance.Normal,
                    string.Format(CultureInfo.InvariantCulture, "Build slot {0} taken ({1}), held until this build process exits.", result.SlotIndex, SlotDirectory));
            }

            if (result.Outcome == BuildSlots.Outcome.Nested)
            {
                domain.SetData(SettledKey, nameof(BuildSlots.Outcome.Nested));
                Log.LogMessage(Microsoft.Build.Framework.MessageImportance.Normal, "Build started by a build: it runs inside that build's slot.");
            }

            return result.Outcome != BuildSlots.Outcome.Cancelled;
        }

        /// <inheritdoc/>
        public void Cancel() => _wait.Cancel();
    }
#endif
}
