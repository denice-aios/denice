// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.ExceptionServices;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Frames;

/// <summary>
/// The threads a frame's per-strand work is split across: half the machine's logical processors, so the orb never fills
/// the CPU on its own (Tim: "I'm good with CPU wokers but only for 1/2 the number of available threads on the system.
/// That way we don't clode the CPU with just this."). The thread that runs a piece of work does one part itself and
/// long-lived threads, made once, do the others at the same time; it returns when every part is done. Handing the work
/// to the workers and waiting for them are [AllocationFree] (DN0118 checks them): the work is one delegate made once by
/// its owner, and each part learns only its number; the work itself is its owner's to check. With one
/// worker no thread is made and the work runs on the calling thread alone. Used by one thread at a time.
/// Each worker says it is done by releasing one count of a semaphore, which the calling thread takes once for each worker:
/// a count is taken whole, so a worker's word that it is done can never be taken as part of the next run's (a
/// <see cref="CountdownEvent"/> sets its event after its count reaches 0, so a late set could end the next run's wait
/// before its workers had done their parts), and the semaphore's lock is made with it, so waiting allocates nothing once
/// the calling thread has waited before.
/// </summary>
internal sealed class OrbWorkers : IDisposable
{
    private readonly Thread[] _threads;
    private readonly SemaphoreSlim[] _go;
    private readonly SemaphoreSlim _done = new(0);
    private Action<int>? _work;
    private ExceptionDispatchInfo? _failure;
    private volatile bool _stopping;

    private OrbWorkers(int count)
    {
        Count = count;
        _threads = new Thread[count - 1];
        _go = new SemaphoreSlim[count - 1];
        for (int at = 0; at < _threads.Length; at++)
        {
            int part = at + 1;
            _go[at] = new SemaphoreSlim(0);
            _threads[at] = new Thread(() => Serve(part)) { IsBackground = true, Name = "Denice orb worker " + part };
            _threads[at].Start();
        }
    }

    /// <summary>Gets how many parts a piece of work is split into, the calling thread's among them.</summary>
    internal int Count { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_stopping)
        {
            return;
        }

        _stopping = true;
        foreach (SemaphoreSlim go in _go)
        {
            _ = go.Release();
        }

        foreach (Thread thread in _threads)
        {
            thread.Join();
        }

        foreach (SemaphoreSlim go in _go)
        {
            go.Dispose();
        }

        _done.Dispose();
    }

    /// <summary>
    /// Gets how many workers a machine's logical processors allow: half of them, at least 1; just 1 when how many it has
    /// is not known, so the work is never spread on a guess. The one place the number is decided.
    /// </summary>
    /// <param name="logicalThreads">The machine's logical processors (<see cref="ProcessorFacts.LogicalThreads"/>).</param>
    /// <returns>The workers.</returns>
    internal static int CountFor(MachineFact<int> logicalThreads)
    {
        ArgumentNullException.ThrowIfNull(logicalThreads);
        return logicalThreads.State == MachineFactState.Known ? Math.Max(1, logicalThreads.Value / 2) : 1;
    }

    /// <summary>Creates the workers, their threads started and waiting for work.</summary>
    /// <param name="count">How many workers, the calling thread among them: at least 1.</param>
    /// <returns>The workers.</returns>
    internal static OrbWorkers Create(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        return new OrbWorkers(count);
    }

    /// <summary>
    /// Runs a piece of work in <see cref="Count"/> parts at once, part 0 on the calling thread, and returns when every part is
    /// done. A part's failure is thrown here, once every part has ended.
    /// </summary>
    /// <param name="work">The work, given its part's number: each part must touch only what is its own.</param>
    internal void Run(Action<int> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (_threads.Length == 0)
        {
            work(0);
            return;
        }

        Start(work);
        try
        {
            work(0);
        }
        finally
        {
            Finish();
        }

        _failure?.Throw();
    }

    // Hands the work to the workers: each is told to go.
    [AllocationFree]
    private void Start(Action<int> work)
    {
        _work = work;
        _failure = null;
        foreach (SemaphoreSlim go in _go)
        {
            _ = go.Release();
        }
    }

    // Waits until every worker has said it is done.
    [AllocationFree]
    private void Finish()
    {
        for (int worker = 0; worker < _threads.Length; worker++)
        {
            _done.Wait();
        }

        _work = null;
    }

    // A worker's thread: each time it is told to go, it runs its part of the work, then says it is done.
    private void Serve(int part)
    {
        SemaphoreSlim go = _go[part - 1];
        while (true)
        {
            go.Wait();
            if (_stopping)
            {
                return;
            }

            try
            {
                _work!(part);
            }
            catch (Exception error) when (Fail(error))
            {
                // The calling thread rethrows it.
            }
            finally
            {
                _ = _done.Release();
            }
        }
    }

    // Keeps a part's failure, the first if more than one fails, for the calling thread to throw.
    private bool Fail(Exception error)
    {
        _ = Interlocked.CompareExchange(ref _failure, ExceptionDispatchInfo.Capture(error), null);
        return true;
    }
}
