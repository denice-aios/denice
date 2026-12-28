// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// The <see cref="IMfNative"/>: the thread's apartment comes from the lookup (<see cref="IComApartment"/>). Made only in the
/// assembly's Register method and handed out only as its interface.
/// </summary>
internal sealed class MfNative : IMfNative
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MfNative"/> class. Made only in the assembly's Register method.
    /// </summary>
    internal MfNative()
    {
    }

    /// <inheritdoc />
    public Session OpenSession()
    {
        // S_OK and S_FALSE both join; RPC_E_CHANGED_MODE fails before either runtime is acquired and is never silently
        // accepted.
        if (!ServiceLookup.Get<IComApartment>().TryJoinMultithreaded(out IDisposable? apartment, out ComFailure failure))
        {
            throw new InvalidOperationException(failure.Describe());
        }

        try
        {
            SinkWriter.StartRuntime();
            return new Session(apartment);
        }
        catch
        {
            apartment.Dispose();
            throw;
        }
    }

    /// <summary>Releases Media Foundation and the matching COM apartment membership.</summary>
    internal sealed class Session : IDisposable
    {
        private readonly Thread _thread = Thread.CurrentThread;
        private readonly IDisposable _apartment;
        private bool _disposed;

        /// <summary>Initializes a new instance of the <see cref="Session"/> class, on the thread that joined the apartment.</summary>
        /// <param name="apartment">The thread's apartment membership, which the session leaves last.</param>
        internal Session(IDisposable apartment)
        {
            _apartment = apartment;
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            RequireThread();
            _disposed = true;
            try
            {
                SinkWriter.StopRuntime();
            }
            finally
            {
                _apartment.Dispose();
            }
        }

        private void RequireThread()
        {
            if (_thread != Thread.CurrentThread)
            {
                throw new InvalidOperationException("Media Foundation must close on the thread that initialized COM.");
            }
        }
    }
}
