// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// What the macOS browser-audio redirection proof (Denice.CrossPlatform.MacOS.Proof) observes, beyond the trace every
/// OS reports (<see cref="IRedirectionProbe"/>): the render cycles and each redirected stream's pulls on the render thread,
/// the redirection's timed control-thread events, and a report after CEF shutdown. A normal run registers one that
/// observes nothing (<see cref="NoCoreAudioProbe"/>).
/// </summary>
internal interface ICoreAudioProbe : IRedirectionProbe
{
    /// <summary>Render thread, no locks or allocation: one Core Audio render cycle starts.</summary>
    /// <param name="hostNanoseconds">The cycle's output time on the host clock.</param>
    /// <param name="frames">The frames requested.</param>
    /// <param name="render">The mixer render.</param>
    void OnCycle(long hostNanoseconds, int frames, IMixerRender render);

    /// <summary>Render thread, no locks or allocation: one redirected stream's pulled samples in a cycle.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="cycle">The mixer cycle.</param>
    /// <param name="first">The first channel's samples.</param>
    /// <param name="second">The second channel's samples.</param>
    [AllocationFree]
    void OnPull(RedirectedStream stream, long cycle, ReadOnlySpan<float> first, ReadOnlySpan<float> second);

    /// <summary>Chromium's control thread: a timed event on a HAL output unit.</summary>
    /// <param name="what">The event.</param>
    /// <param name="unit">The HAL output unit, written as its address.</param>
    /// <param name="stream">The unit's stream, or null.</param>
    /// <param name="mixer">The mixer core pulling the streams, or null before the redirection is installed.</param>
    void OnControl(string what, Handle unit, RedirectedStream? stream, IMixer? mixer);

    /// <summary>Reports the browser audio after CEF shutdown.</summary>
    /// <param name="core">The browser mixer's core.</param>
    void Report(IMixer core);
}
