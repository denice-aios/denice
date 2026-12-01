// Copyright (c) Denice.ai. All rights reserved.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>Captures startup protocol errors before CEF initializes, then restores the original Xlib handler.</summary>
[SuppressMessage("Design", "CA2216", Justification = "The startup thread must restore the global Xlib callback and release its monitor; a finalizer cannot do either safely.")]
internal sealed class X11StartupErrors : IDisposable, IX11ErrorTarget
{
    private static readonly IX11Display X11 = X11Display.Shared;
    private static readonly object Gate = new();
    private static X11StartupErrors? _active;
    private readonly nint _display;
    private readonly ICallbackFailures _failures;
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
            End();
            _disposed = true;
        }
    }

    /// <inheritdoc />
    public bool OnError(nint display, byte errorCode)
    {
        try
        {
            if (display != _display || !ReferenceEquals(_active, this))
            {
                return false;
            }

            // The protocol error is data: Complete reports it on the startup thread.
            _error = errorCode;
            return true;
        }
        catch (Exception failure) when (_failures.Record(CallbackSites.X11Error, failure))
        {
            // A managed exception must not unwind into Xlib; the frame loop rethrows it.
            return true;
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
            X11.BeginErrorCapture(scope);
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

    private static void End()
    {
        X11.EndErrorCapture();
        _active = null;
        Monitor.Exit(Gate);
    }
}
