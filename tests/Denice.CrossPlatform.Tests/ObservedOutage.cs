// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The web-server outage a recovery recording observed, read from the run's lines (Diagnostics run control, "Recording:
/// compare the MP4 with the observed outage"): it starts at the failed host's observed stop
/// (<c>webserver.application failed ... timestamp=</c>) and ends at the replacement's completed readiness, input check
/// included (<c>webserver.application ready ... timestamp=</c> of the revision the wait's <c>recovered</c> line names), both
/// on the lookup's clock. The recording's movie origin (<c>recording origin timestamp= frequency=</c>) turns any moment into
/// movie seconds: (timestamp − origin) / frequency.
/// </summary>
/// <param name="FailedAt">The failed host's observed stop, a clock timestamp.</param>
/// <param name="ReadyAt">The replacement's readiness, a clock timestamp.</param>
/// <param name="Origin">The recording's movie origin, a clock timestamp.</param>
/// <param name="Frequency">The clock's timestamps per second.</param>
/// <param name="Revision">The replacement's page revision.</param>
internal sealed record ObservedOutage(long FailedAt, long ReadyAt, long Origin, long Frequency, long Revision)
{
    /// <summary>Gets the outage's length in seconds: (ReadyAt − FailedAt) / frequency.</summary>
    internal double Seconds => (ReadyAt - FailedAt) / (double)Frequency;

    /// <inheritdoc />
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"Observed outage: the host stopped at movie {MovieSeconds(FailedAt):F3} s, revision {Revision} was ready at movie {MovieSeconds(ReadyAt):F3} s: {Seconds:F3} s.");

    /// <summary>Reads the outage the run observed from its lines.</summary>
    /// <param name="lines">The run's lines.</param>
    /// <returns>The outage.</returns>
    /// <exception cref="InvalidOperationException">A line the outage needs is missing.</exception>
    internal static ObservedOutage Read(RunLines lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        string recovered = lines.First("webserver.application recovered ");
        if (string.Equals(RunLines.Field(recovered, "failed"), "none", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The wait observed no failure before the recovery: " + recovered);
        }

        string revision = RunLines.Field(recovered, "revision");
        string failed = lines.First("webserver.application failed ");
        string ready = lines.Lines.FirstOrDefault(line => line.StartsWith("webserver.application ready ", StringComparison.Ordinal) && string.Equals(RunLines.Field(line, "revision"), revision, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("The run wrote no readiness of the recovered revision " + revision);
        string origin = lines.First("recording origin ");
        return new ObservedOutage(
            Number(failed, "timestamp"),
            Number(ready, "timestamp"),
            Number(origin, "timestamp"),
            Number(origin, "frequency"),
            long.Parse(revision, CultureInfo.InvariantCulture));
    }

    /// <summary>Gets a moment's movie seconds: (timestamp − origin) / frequency.</summary>
    /// <param name="timestamp">The moment, a clock timestamp.</param>
    /// <returns>Its seconds in the recording's movie.</returns>
    internal double MovieSeconds(long timestamp) => (timestamp - Origin) / (double)Frequency;

    private static long Number(string line, string name) => long.Parse(RunLines.Field(line, name), CultureInfo.InvariantCulture);
}
