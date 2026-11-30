// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Windows.Browser;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>Balances COM initialization on the recording owner thread.</summary>
internal static class MfNative
{
    /// <summary>Begins a balanced COM and Media Foundation lifetime on the calling thread.</summary>
    /// <returns>The thread-affine lifetime owner.</returns>
    internal static Session OpenSession()
    {
        // S_OK and S_FALSE both acquire a reference; RPC_E_CHANGED_MODE fails
        // before either runtime is acquired and is never silently accepted.
        new Result(ComNative.InitializeMultithreaded()).CheckError();
        try
        {
            MediaFactory.MFStartup().CheckError();
            return new Session();
        }
        catch
        {
            ComNative.Uninitialize();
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
                MediaFactory.MFShutdown().CheckError();
            }
            finally
            {
                ComNative.Uninitialize();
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
