// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.CrossPlatform.Windows.Native.Hardware.Recording;
using SharpGen.Runtime;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>
/// Balances COM initialization on the recording owner thread; the registered <see cref="MediaSessionMaker"/> opens its
/// session. The COM runtime owner comes from the lookup.
/// </summary>
internal static class MfNative
{
    /// <summary>Begins a balanced COM and Media Foundation lifetime on the calling thread.</summary>
    /// <returns>The thread-affine lifetime owner.</returns>
    internal static Session OpenSession()
    {
        // S_OK and S_FALSE both acquire a reference; RPC_E_CHANGED_MODE fails
        // before either runtime is acquired and is never silently accepted.
        IComRuntime com = ServiceLookup.Get<IComRuntime>();
        new Result(com.InitializeMultithreaded()).CheckError();
        try
        {
            SinkWriter.StartRuntime();
            return new Session();
        }
        catch
        {
            com.Uninitialize();
            throw;
        }
    }

    /// <summary>Releases Media Foundation and the matching COM apartment reference.</summary>
    internal sealed class Session : IDisposable
    {
        private readonly Thread _thread = Thread.CurrentThread;
        private bool _disposed;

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
                ServiceLookup.Get<IComRuntime>().Uninitialize();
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
