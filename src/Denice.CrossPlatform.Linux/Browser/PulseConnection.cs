// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// DENICE's own connection to the PulseAudio-compatible server: a threaded mainloop and a ready context, opened through
/// DENICE's own libpulse imports. Every call into the context is made with the mainloop locked. Like Chromium's own
/// PulseAudio client, it never autospawns a server: a server answers only if it is already running.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6640", Justification = "Browser audio redirection: libpulse callbacks take unmanaged pointers.")]
internal sealed unsafe partial class PulseConnection : IDisposable
{
    /// <summary>PA_CONTEXT_NOAUTOSPAWN.</summary>
    private const int NoAutospawn = 1;

    /// <summary>PA_CONTEXT_FAILED.</summary>
    private const int ContextFailed = 5;

    /// <summary>PA_CONTEXT_TERMINATED.</summary>
    private const int ContextTerminated = 6;

    private bool _disposed;

    private PulseConnection(nint mainloop, nint context)
    {
        Mainloop = mainloop;
        Context = context;
    }

    /// <summary>Gets the callback that signals the mainloop given as its userdata (state and success callbacks).</summary>
    internal static nint SignalCallback => (nint)(delegate* unmanaged<nint, nint, void>)&Signal;

    /// <summary>Gets the threaded mainloop.</summary>
    internal nint Mainloop { get; }

    /// <summary>Gets the ready context.</summary>
    internal nint Context { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Locked(() =>
        {
            PulseNative.ContextDisconnect(Context);
            PulseNative.ContextUnref(Context);
        });
        PulseNative.MainloopStop(Mainloop);
        PulseNative.MainloopFree(Mainloop);
    }

    /// <summary>
    /// Connects to the default server and waits, bounded by the clock, until the context is ready; returns null when no
    /// PulseAudio-compatible server answers: libpulse is not installed, the connection is refused or fails, or the
    /// context is not ready within five seconds.
    /// </summary>
    /// <param name="name">The client name.</param>
    /// <param name="clock">The injected clock.</param>
    /// <returns>The connection, or null.</returns>
    internal static PulseConnection? TryOpen(string name, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        nint mainloop;
        try
        {
            mainloop = PulseNative.MainloopNew();
        }
        catch (DllNotFoundException)
        {
            return null;
        }

        nint context = PulseNative.ContextNew(PulseNative.MainloopGetApi(mainloop), name);
        PulseNative.ContextSetStateCallback(context, SignalCallback, mainloop);
        if (PulseNative.ContextConnect(context, 0, NoAutospawn, 0) < 0 || PulseNative.MainloopStart(mainloop) < 0)
        {
            PulseNative.ContextUnref(context);
            PulseNative.MainloopFree(mainloop);
            return null;
        }

        var connection = new PulseConnection(mainloop, context);
        int state = 0;
        try
        {
            connection.WaitUntil(
                () =>
                {
                    state = PulseNative.ContextGetState(context);
                    return Classify(state) != ServerAnswer.Pending;
                },
                clock,
                "the server connection");
        }
        catch (TimeoutException)
        {
            state = 0;
        }

        if (Classify(state) == ServerAnswer.Ready)
        {
            return connection;
        }

        connection.Dispose();
        return null;
    }

    /// <summary>Classifies a pa_context_state_t while a connection is being made.</summary>
    /// <param name="state">The context state.</param>
    /// <returns>Whether the server has answered, refused, or not yet settled.</returns>
    internal static ServerAnswer Classify(int state) => state switch
    {
        PulseNative.ContextReady => ServerAnswer.Ready,
        ContextFailed or ContextTerminated => ServerAnswer.Refused,
        _ => ServerAnswer.Pending,
    };

    /// <summary>Creates a 48 kHz float stream whose state changes signal the mainloop; call with the mainloop locked.</summary>
    /// <param name="name">The stream name.</param>
    /// <param name="channels">The channel count.</param>
    /// <returns>The stream.</returns>
    internal nint NewStream(string name, byte channels)
    {
        var spec = new PulseNative.SampleSpec { Format = PulsePlaybackStream.Float32, Rate = Denice.CrossPlatform.Browser.MixerCore.SampleRate, Channels = channels };
        nint stream = PulseNative.StreamNew(Context, name, &spec, 0);
        PulseNative.StreamSetStateCallback(stream, SignalCallback, Mainloop);
        return stream;
    }

    /// <summary>Runs work with the mainloop locked.</summary>
    /// <param name="work">The work.</param>
    internal void Locked(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        PulseNative.MainloopLock(Mainloop);
        try
        {
            work();
        }
        finally
        {
            PulseNative.MainloopUnlock(Mainloop);
        }
    }

    /// <summary>Waits until a condition read under the lock holds, polling every few milliseconds, at most five seconds.</summary>
    /// <param name="done">The condition.</param>
    /// <param name="clock">The injected clock.</param>
    /// <param name="what">What is awaited, for the failure.</param>
    internal void WaitUntil(Func<bool> done, TimeProvider clock, string what)
    {
        ArgumentNullException.ThrowIfNull(done);
        ArgumentNullException.ThrowIfNull(clock);
        long started = clock.GetTimestamp();
        while (true)
        {
            bool finished = false;
            Locked(() => finished = done());
            if (finished)
            {
                return;
            }

            if (clock.GetElapsedTime(started) > TimeSpan.FromSeconds(5))
            {
                throw new TimeoutException($"PulseAudio did not complete {what} within five seconds.");
            }

            Task.Delay(TimeSpan.FromMilliseconds(2), clock).GetAwaiter().GetResult();
        }
    }

    [UnmanagedCallersOnly]
    private static void Signal(nint source, nint mainloop) => PulseNative.MainloopSignal(mainloop, 0);
}
