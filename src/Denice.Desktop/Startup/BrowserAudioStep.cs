// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Denice.Abstractions.Contracts;
using Denice.Desktop.Audio;

namespace Denice.Desktop.Startup;

/// <summary>
/// The start step proven by the page's warm-up lead, the static and hum, arriving in the browser's audio exactly as Lead-in
/// 50 and heard at its planned frames: the mixer's lead-in check (<see cref="Audio.BrowserLeadIn"/>) reports to the evidence
/// of this step's current attempt, which only the start's coordinator, held by the owner, hands out
/// (<see cref="StartupCoordinator.EvidenceOf"/>) when the finish is planned.
/// </summary>
internal sealed class BrowserAudioStep : IStartupStep
{
    /// <summary>The step's name.</summary>
    internal const string StepName = "browser audio";

    /// <summary>The status part this step is the start's one check of.</summary>
    internal const string Part = IStatus.WebEngineAudio;

    private BrowserLeadIn? _lead;

    /// <summary>Initializes a new instance of the <see cref="BrowserAudioStep"/> class. Made only in the assembly's Register method.</summary>
    internal BrowserAudioStep()
    {
    }

    /// <inheritdoc />
    public string Name => StepName;

    /// <inheritdoc />
    public Type? Source => null;

    /// <inheritdoc />
    public string Proof =>
        Volatile.Read(ref _lead) is { Status: BrowserLeadIn.LeadStatus.Proven } lead
            ? string.Create(CultureInfo.InvariantCulture, $"lead stream {lead.FirstStream} heard from frame {lead.HeardFrom}, {lead.Received} frames")
            : "unproven";

    /// <summary>
    /// Gets the fixed descriptions of a loss this step's evidence may report, the lead's and the page's, which the
    /// registration's permission to start degraded declares.
    /// </summary>
    internal static IReadOnlyList<string> LossDescriptions { get; } =
        [BrowserLeadIn.ArrivedEarly, BrowserLeadIn.Misplaced, BrowserLeadIn.Late, BrowserLeadIn.StreamEnded, BrowserLeadIn.Different, PageLeadIn.NotPrepared, PageLeadIn.NotStarted];

    /// <inheritdoc />
    public Task StartAsync(IStartupEvidence evidence, CancellationToken stop)
    {
        // The evidence stays with the coordinator: only the start's owner, which holds it, reports this step's proof.
        Volatile.Write(ref _lead, null);
        return Task.CompletedTask;
    }

    /// <summary>The owner planned the attempt's lead: its check is what proves the step.</summary>
    /// <param name="lead">The lead's check.</param>
    internal void Planned(BrowserLeadIn lead) => Volatile.Write(ref _lead, lead);
}
