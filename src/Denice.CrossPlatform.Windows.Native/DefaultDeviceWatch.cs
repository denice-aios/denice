// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// A watch of the default render endpoint (<see cref="IRenderEndpoint.TryWatchDefault"/>): DENICE's enumerator and the
/// notification client registered on it. Disposing it unregisters the client and releases both, once.
/// </summary>
internal sealed class DefaultDeviceWatch : IDisposable
{
    private readonly IMMDeviceEnumerator _enumerator;
    private readonly nint _notifications;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="DefaultDeviceWatch"/> class.</summary>
    /// <param name="enumerator">The enumerator, whose wrapper this watch releases.</param>
    /// <param name="notifications">The registered notification client, with the reference this watch releases.</param>
    internal DefaultDeviceWatch(IMMDeviceEnumerator enumerator, nint notifications)
    {
        _enumerator = enumerator;
        _notifications = notifications;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ = _enumerator.UnregisterEndpointNotificationCallback(_notifications);
        _ = ServiceLookup.Get<IComRuntime>().Release(_notifications);
        ComNative.FinalRelease(_enumerator);
    }
}
