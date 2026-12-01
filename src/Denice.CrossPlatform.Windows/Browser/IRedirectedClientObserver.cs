// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>What the audio redirection proof observes of one redirected WASAPI client (<see cref="IWindowsRedirectionProbe.ObserveClient"/>).</summary>
internal interface IRedirectedClientObserver
{
    /// <summary>Chromium stopped the client.</summary>
    void Stopped();

    /// <summary>Chromium reset the client; the queue is still intact.</summary>
    void Reset();

    /// <summary>Chromium released one buffer, as planar stereo.</summary>
    /// <param name="left">The left channel.</param>
    /// <param name="right">The right channel.</param>
    void Released(ReadOnlySpan<float> left, ReadOnlySpan<float> right);

    /// <summary>The client answered IAudioClock::GetPosition.</summary>
    /// <param name="position">The position reported.</param>
    /// <param name="counter">The QPC counter reported, in 100 ns units.</param>
    void Position(long position, long counter);
}
