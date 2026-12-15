// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The <see cref="IComApartment"/> task over the COM runtime owner (<see cref="IComRuntime"/>), which makes the calls. Made
/// only in <see cref="Registration.Register"/>.
/// </summary>
internal sealed class ComApartment : IComApartment
{
    /// <summary>Initializes a new instance of the <see cref="ComApartment"/> class.</summary>
    internal ComApartment()
    {
    }

    /// <inheritdoc />
    public bool TryJoinMultithreaded([NotNullWhen(true)] out IDisposable? membership, out ComFailure failure)
    {
        // S_OK and S_FALSE both take a reference; RPC_E_CHANGED_MODE fails and is never silently accepted.
        int status = ServiceLookup.Get<IComRuntime>().InitializeMultithreaded();
        if (status < 0)
        {
            membership = null;
            failure = new ComFailure("CoInitializeEx", status);
            return false;
        }

        membership = new ComApartmentMembership();
        failure = default;
        return true;
    }
}
