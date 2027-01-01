// Copyright (c) Denice.ai. All rights reserved.

using System;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Composition;

namespace Denice.Desktop.Startup;

/// <summary>
/// A start step proven by one of the status door's parts being Up (<see cref="IStatus"/>): the web engine's graphics, the
/// application server or the application page. The run's main loop reads the parts on each pass through their shared
/// <see cref="StatusWatch"/>; Up proves the step for the current attempt, once. From then on the part's health is its
/// status's, degraded and recovered as any running part's: a later Down neither takes the proof back nor holds the
/// transition. A Down before the part was first proven only leaves the step waiting.
/// <para>
/// A step with an evidence source (<see cref="IStatusEvidence"/>: production binds every part, the web engine's graphics to
/// its drawing process, the application page to its checked revision, the application server to its ready revision shown
/// as that page) is bound to it: Up proves the attempt only with evidence its source observed after the attempt began, and the step asks the
/// source for such evidence when the attempt begins, so a part that stayed healthy is observed again where it stands, never
/// forced down. The proof names the identity it was proven by. A bare Up carried over from an earlier attempt proves
/// nothing.
/// </para>
/// <para>
/// A step with no source (tests that drive the status door alone) is proven by its Up alone, its identity unbound. An Up
/// already standing when a later attempt begins proves nothing for it until a pass of the new attempt reads the part not Up
/// and then Up again.
/// </para>
/// </summary>
internal sealed class StatusStep : IStartupStep
{
    private readonly string _part;
    private readonly IStatusEvidence? _source;
    private IStartupEvidence? _evidence;
    private long _begunAt;
    private StatusIdentity _proof;
    private volatile bool _proven;
    private volatile bool _proofTaken;
    private volatile bool _stale;
    private int _starts;

    /// <summary>
    /// Initializes a new instance of the <see cref="StatusStep"/> class, unbound: its Up alone proves it. Made only in the
    /// assembly's Register method.
    /// </summary>
    /// <param name="part">The status part, one of <see cref="Parts"/>.</param>
    internal StatusStep(string part)
        : this(part, source: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="StatusStep"/> class. Made only in the assembly's Register method.</summary>
    /// <param name="part">The status part, one of <see cref="Parts"/>.</param>
    /// <param name="source">The source whose evidence the step's proof is bound to; null for none.</param>
    internal StatusStep(string part, IStatusEvidence? source)
    {
        _source = source;
        if (!Parts.Contains(part, StringComparer.Ordinal))
        {
            throw new ArgumentException($"'{part}' is not a status part a status step checks.", nameof(part));
        }

        _part = part;
    }

    /// <inheritdoc />
    public string Name => _part;

    /// <inheritdoc />
    public Type? Source => _source?.GetType();

    /// <inheritdoc />
    public string Proof
    {
        get
        {
            if (_source is null)
            {
                return "Up, unbound";
            }

            // The proof the attempt took, kept after a later loss: a commit decided before the loss used it.
            return _proofTaken ? _source.Describe(_proof) : "unproven";
        }
    }

    /// <summary>
    /// Gets the status parts a status step checks at the start: every part but the two audio parts, whose one check each is
    /// their own step (<see cref="BrowserAudioStep"/> for Web Audio, <see cref="MixerOutputStep"/> for Denice Audio).
    /// </summary>
    internal static IReadOnlyList<string> Parts { get; } = [.. IStatus.Parts.Except([BrowserAudioStep.Part, MixerOutputStep.Part], StringComparer.Ordinal)];

    /// <summary>Gets a value indicating whether the step is proven for the current attempt.</summary>
    internal bool Proven => _proven;

    /// <inheritdoc />
    public Task StartAsync(IStartupEvidence evidence, CancellationToken stop)
    {
        _proven = false;
        _proofTaken = false;
        _begunAt = ServiceLookup.Get<TimeProvider>().GetTimestamp();
        _stale = _source is null && Interlocked.Increment(ref _starts) > 1 && IsUp(ServiceLookup.Get<IStatus>().Read(_part));
        _source?.WantFresh(_begunAt);
        Volatile.Write(ref _evidence, evidence);
        return Task.CompletedTask;
    }

    /// <summary>Main thread, on each pass until proven: proves the step once its part is Up with evidence from this start.</summary>
    internal void Observe()
    {
        // Proven once for this start: from then on the part's health is its status's, degraded and recovered as any running
        // part's, and never takes the proof back.
        if (Volatile.Read(ref _evidence) is not { } evidence || _proven)
        {
            return;
        }

        MachineFact<PartState> part = ServiceLookup.Get<IStatus>().Read(_part);
        bool up = IsUp(part);
        if (_stale)
        {
            _stale = up;
            return;
        }

        if (up && Fresh() is { } proof)
        {
            // The proof is written before the volatile flag that publishes it to the step's proof text.
            _proof = proof;
            _proofTaken = true;
            _proven = true;
            evidence.ReportReady();
        }
    }

    private static bool IsUp(MachineFact<PartState> part) => part.State == MachineFactState.Known && part.Value == PartState.Up;

    // The identity the step can be proven by now: its source's evidence observed after the attempt began; for a step with no
    // source, its Up alone.
    private StatusIdentity? Fresh()
    {
        if (_source is null)
        {
            return default(StatusIdentity);
        }

        return _source.Current is { } current && current.At > _begunAt ? current : null;
    }
}
