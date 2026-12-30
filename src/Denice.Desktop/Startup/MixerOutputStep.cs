// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.Desktop.Startup;

/// <summary>
/// The start's mixer output step (#335): proven once for the start, when the mixer's output has rendered a cycle with no output failure recorded
/// since the mixer was made. An output failure is a failed render, a lost output device or a failed output write
/// (<see cref="MixerCore.OutputFailures"/>); a recording drop is not one, and never hides one, since every output failure is
/// counted. A failure before the proof keeps the start closed and names this step, and one recorded after the proof and
/// before Online is read by the boundary's decision in the hit's own cycle (<see cref="CheckBeforeCommit"/>) and withholds
/// the hit. The start's owner observes the step on each pass of the main loop (<see cref="Observe"/>), as it does the status
/// steps: no wait, no timer and no thread of its own.
/// </summary>
internal sealed class MixerOutputStep : IStartupStep, IStartupCommitCheck
{
    private const string FailedAfterProof = "the mixer's output recorded a failure before the transition";

    private IStartupEvidence? _evidence;
    private long _cycles;
    private bool _proven;
    private bool _decided;

    /// <summary>Initializes a new instance of the <see cref="MixerOutputStep"/> class.</summary>
    internal MixerOutputStep()
    {
    }

    /// <inheritdoc />
    public string Name => "mixer output";

    /// <inheritdoc />
    public string Proof =>
        Volatile.Read(ref _proven)
            ? string.Create(CultureInfo.InvariantCulture, $"{Interlocked.Read(ref _cycles)} cycles rendered, no output failure since the mixer started")
            : "unproven";

    /// <inheritdoc />
    public Task StartAsync(IStartupEvidence evidence, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        _decided = false;
        Volatile.Write(ref _proven, false);
        Volatile.Write(ref _evidence, evidence);
        Observe();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void CheckBeforeCommit()
    {
        // On the audio thread, inside the boundary's decision: one counter read, and a reason written when the step was made.
        if (Volatile.Read(ref _proven) && ServiceLookup.Get<MixerCore>().OutputFailures != 0 && Volatile.Read(ref _evidence) is { } evidence)
        {
            Volatile.Write(ref _proven, false);
            evidence.ReportLost(FailedAfterProof);
        }
    }

    /// <summary>
    /// Main thread, once per pass of the start's owner until decided: loses the step when the mixer's output has recorded any
    /// failure since the mixer was made, and proves it once the output has rendered a cycle with none.
    /// </summary>
    internal void Observe()
    {
        if (_decided || Volatile.Read(ref _evidence) is not { } evidence)
        {
            return;
        }

        MixerCore mixer = ServiceLookup.Get<MixerCore>();
        if (mixer.OutputFailures != 0)
        {
            _decided = true;
            evidence.ReportLost($"the mixer's output recorded {mixer.OutputFailures} failure(s) since it started, first: {mixer.OutputFailure}");
        }
        else if (mixer.Cycles > 0)
        {
            _decided = true;
            Interlocked.Exchange(ref _cycles, mixer.Cycles);
            Volatile.Write(ref _proven, true);
            evidence.ReportReady();
        }
    }
}
