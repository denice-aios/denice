// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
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
    private BrowserLeadIn? _lead;

    /// <summary>Initializes a new instance of the <see cref="BrowserAudioStep"/> class. Made only in the assembly's Register method.</summary>
    internal BrowserAudioStep()
    {
    }

    /// <inheritdoc />
    public string Name => "browser audio";

    /// <inheritdoc />
    public string Proof =>
        Volatile.Read(ref _lead) is { Status: BrowserLeadIn.LeadStatus.Proven } lead
            ? string.Create(CultureInfo.InvariantCulture, $"lead stream {lead.FirstStream} heard from frame {lead.HeardFrom}, {lead.Received} frames")
            : "unproven";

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
