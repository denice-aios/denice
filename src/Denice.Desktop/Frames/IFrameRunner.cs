// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Recording;

namespace Denice.Desktop.Frames;

/// <summary>
/// Where the run's frames render after the first, and where the recording's work runs: in the app, the frames thread
/// (<see cref="FrameThread"/>), so the orb plays while the main thread is busy starting the browser.
/// </summary>
internal interface IFrameRunner : IDisposable
{
    /// <summary>Gets a value indicating whether the runner is open: between <see cref="Open"/> and <see cref="Close"/>.</summary>
    bool IsOpen { get; }

    /// <summary>Opens the runner over one run's frames, rendering nothing until <see cref="StartFrames"/>.</summary>
    /// <param name="frames">The run's frames, disposed after the runner closes.</param>
    void Open(DesktopFrames frames);

    /// <summary>Closes the runner: its thread finishes its queued work and ends. A closed runner may be opened again.</summary>
    void Close();

    /// <summary>Starts the frame clock and the recording and renders the first frame; returns once it is presented.</summary>
    /// <param name="encoders">Creates the recording's encoder, or <see langword="null"/> for no recording.</param>
    /// <exception cref="RecordingException">The encoder could not start or failed before its first frame.</exception>
    void StartFrames(Func<IVideoEncoder>? encoders);

    /// <summary>Stops rendering; the recording's work still runs. Returns once no frame is being rendered.</summary>
    void StopRendering();

    /// <summary>Runs work where the recording runs and waits for it, rethrowing its failure.</summary>
    /// <param name="work">The work.</param>
    void Invoke(Action work);

    /// <summary>Hands work to where the recording runs without waiting; its failure ends the run through <see cref="ThrowIfFailed"/>.</summary>
    /// <param name="work">The work.</param>
    void Post(Action work);

    /// <summary>
    /// Sets work to run where the recording runs on every pass, before its posted work: the recording's audio hand-off, made
    /// once so a pass makes nothing for it. Its failure ends the run through <see cref="ThrowIfFailed"/>.
    /// </summary>
    /// <param name="pass">The work.</param>
    void Every(Action pass);

    /// <summary>
    /// The main thread's tick, which asks the browser for its frames on the frame clock's own schedule: a runner with its own
    /// thread renders there and does nothing here; one that renders on the main thread renders the current slot here.
    /// </summary>
    void Tick();

    /// <summary>Rethrows, on the calling thread, the first failure of rendering or posted work.</summary>
    void ThrowIfFailed();
}
