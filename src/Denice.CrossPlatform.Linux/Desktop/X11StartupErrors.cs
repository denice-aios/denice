// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>Captures startup protocol errors before CEF initializes, then restores the original Xlib handler.</summary>
[SuppressMessage("Design", "CA2216", Justification = "The startup thread must restore the global Xlib callback and release its monitor; a finalizer cannot do either safely.")]
[SuppressMessage("Security", "S6640", Justification = "The Xlib error callback uses the published LP64 XErrorEvent ABI.")]
internal sealed unsafe class X11StartupErrors : IDisposable
{
    private static readonly IX11Display X11 = X11Display.Shared;
    private static readonly object Gate = new();
    private static X11StartupErrors? _active;
    private readonly nint _display;
    private readonly ICallbackFailures _failures;
    private nint _previous;
    private int _error;
    private bool _disposed;

    private X11StartupErrors(nint display, ICallbackFailures failures)
    {
        _display = display;
        _failures = failures;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!_disposed)
        {
            End(this);
            _disposed = true;
        }
    }

    /// <summary>Begins a startup scope before other Xlib clients start.</summary>
    /// <param name="display">The startup connection.</param>
    /// <param name="failures">The run's graphics recorder, which the error handler reports its own failures through.</param>
    /// <returns>The scope restoring the prior handler.</returns>
    internal static X11StartupErrors Begin(nint display, ICallbackFailures failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        Monitor.Enter(Gate);
        if (_active is not null)
        {
            Monitor.Exit(Gate);
            throw new InvalidOperationException("X11 startup error scopes cannot be nested.");
        }

        var scope = new X11StartupErrors(display, failures);
        try
        {
            _active = scope;
            scope._previous = X11.SetErrorHandler((nint)(delegate* unmanaged<nint, nint, int>)&OnError);
            return scope;
        }
        catch
        {
            _active = null;
            Monitor.Exit(Gate);
            throw;
        }
    }

    /// <summary>Drains asynchronous protocol errors while the startup callback is installed.</summary>
    internal void Complete()
    {
        _ = X11.Sync(_display);
        if (_error != 0)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"X11 rejected desktop startup with protocol error {_error}."));
        }
    }

    private static void End(X11StartupErrors scope)
    {
        _ = X11.SetErrorHandler(scope._previous);
        _active = null;
        Monitor.Exit(Gate);
    }

    [UnmanagedCallersOnly]
    private static int OnError(nint display, nint error)
    {
        X11StartupErrors? scope = _active;
        if (scope is null)
        {
            return 0;
        }

        try
        {
            if (display == scope._display)
            {
                // The protocol error is data: XErrorEvent.error_code follows display, resource ID and serial, and Complete
                // reports it on the startup thread.
                scope._error = *((byte*)error + 32);
                return 0;
            }

            return scope._previous != 0 ? ((delegate* unmanaged<nint, nint, int>)scope._previous)(display, error) : 0;
        }
        catch (Exception failure) when (scope._failures.Record(CallbackSites.X11Error, failure))
        {
            // A managed exception must not unwind into Xlib; the frame loop rethrows it.
            return 0;
        }
    }
}
