// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;
using Denice.CrossPlatform.Failures;
using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// Captures startup protocol errors before CEF initializes, then restores the original Xlib handler. One scope is open at
/// a time: <see cref="Begin"/> waits for an open scope on another thread to end, and refuses one nested on its own thread.
/// </summary>
internal sealed class X11StartupErrors : IX11StartupErrors
{
    private readonly object _gate = new();
    private nint _display;
    private CallbackFailures? _failures;
    private int _error;
    private bool _active;

    /// <summary>Initializes a new instance of the <see cref="X11StartupErrors"/> class; made only in
    /// <see cref="Registration.Register"/>.</summary>
    internal X11StartupErrors()
    {
    }

    /// <inheritdoc />
    public bool OnError(nint display, byte errorCode)
    {
        // Xlib's error handler, on the thread that made the failing request, while the scope is open.
        try
        {
            if (!_active || display != _display)
            {
                return false;
            }

            // The protocol error is data: Complete reports it on the startup thread.
            _error = errorCode;
            return true;
        }
        catch (Exception failure) when (_failures?.Record(X11CallbackSites.X11Error, failure) ?? false)
        {
            // A managed exception must not unwind into Xlib; the frame loop rethrows it.
            return true;
        }
    }

    /// <inheritdoc />
    public void Begin(nint display, CallbackFailures failures)
    {
        ArgumentNullException.ThrowIfNull(failures);
        Monitor.Enter(_gate);
        if (_active)
        {
            Monitor.Exit(_gate);
            throw new InvalidOperationException("X11 startup error scopes cannot be nested.");
        }

        try
        {
            _display = display;
            _failures = failures;
            _error = 0;
            _active = true;
            ServiceLookup.Get<IX11Display>().BeginErrorCapture(this);
        }
        catch
        {
            Reset();
            Monitor.Exit(_gate);
            throw;
        }
    }

    /// <inheritdoc />
    public void Complete()
    {
        _ = ServiceLookup.Get<IX11Display>().Sync(_display);
        if (_error != 0)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"X11 rejected desktop startup with protocol error {_error}."));
        }
    }

    /// <inheritdoc />
    public void End()
    {
        if (!_active)
        {
            return;
        }

        try
        {
            ServiceLookup.Get<IX11Display>().EndErrorCapture();
        }
        finally
        {
            Reset();
            Monitor.Exit(_gate);
        }
    }

    private void Reset()
    {
        _active = false;
        _display = 0;
        _failures = null;
    }
}
