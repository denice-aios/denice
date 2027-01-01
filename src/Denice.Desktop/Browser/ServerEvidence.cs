// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Startup;

namespace Denice.Desktop.Browser;

/// <summary>
/// The application server's evidence (<see cref="IStatusEvidence"/>): the supervisor's ready snapshot
/// (<see cref="IApplicationSession.State"/>: its revision, which increases on every start attempt and published transition,
/// and its ready address) bound to the page shown: the snapshot's revision must be the revision whose page last answered its
/// check (<see cref="ApplicationPageWatch"/>), and the evidence's moment is that check's. The server reports its Up only once
/// the page of its attempt's revision is ready, after the attempt before it reported Down, so a ready snapshot of revision R
/// with R's page ready names the server attempt that Up belongs to. Another revision, no ready address, or the page of
/// another revision leaves none. Reads only immutable snapshots: safe on any thread, the audio thread's commit included.
/// It reads the session the desktop run runs with (<see cref="DesktopRunSession"/>). Made only in the assembly's Register method.
/// </summary>
internal sealed class ServerEvidence : IStatusEvidence
{
    /// <summary>Initializes a new instance of the <see cref="ServerEvidence"/> class. Made only in the assembly's Register method.</summary>
    internal ServerEvidence()
    {
    }

    /// <inheritdoc />
    public StatusIdentity? Current
    {
        get
        {
            if (ServiceLookup.Get<DesktopRunSession>().Session is not { } session || session.State is not { Address: not null } state)
            {
                return null;
            }

            return ServiceLookup.Get<ApplicationPageWatch>().Current is { } page && page.PageRevision == state.Revision
                ? new StatusIdentity(state.Revision, 0, page.ReadyAt)
                : null;
        }
    }

    /// <inheritdoc />
    public void WantFresh(long after) => ServiceLookup.Get<ApplicationPageWatch>().WantFresh(after);

    /// <inheritdoc />
    public string Describe(StatusIdentity identity) => string.Create(CultureInfo.InvariantCulture, $"server revision {identity.Instance} with a ready address");
}
