// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// One Chromium output stream the redirection has taken over, with what the mixer needs to pull its samples. Chromium's
/// render callback is reached as an <see cref="IAudioRenderSource"/> and fills the stream's pinned channel buffers, so the
/// stream holds no pointers.
/// </summary>
internal sealed class RedirectedStream : IRedirectedSource, IDisposable
{
    private const int MaximumFrames = 4096;
    private const int MaximumChannels = 8;
    private bool _disposed;

    private RedirectedStream(nint unit)
    {
        Unit = unit;
    }

    /// <summary>Gets the largest frame count one pull may request.</summary>
    internal static int FrameCapacity => MaximumFrames;

    /// <summary>Gets the real, never-started HAL output unit Chromium created.</summary>
    internal nint Unit { get; }

    /// <summary>
    /// Gets or sets Chromium's render callback, which it passed with kAudioUnitProperty_SetRenderCallback, as a source; null
    /// until Chromium sets one, or after it removes it.
    /// </summary>
    internal IAudioRenderSource? Source { get; set; }

    /// <summary>Gets or sets the stream format Chromium set: the device's rate, 1 to 8 non-interleaved float channels.</summary>
    internal StreamFormat Format { get; set; }

    /// <summary>Gets or sets the channel labels Chromium set with kAudioUnitProperty_AudioChannelLayout, if any.</summary>
    internal uint[] ChannelLabels { get; set; } = [];

    /// <summary>Gets or sets the stream's converter to 48 kHz stereo, or null when it is already 48 kHz stereo.</summary>
    internal StreamRateConverter? Converter { get; set; }

    /// <summary>Gets or sets the output device Chromium selected, default or explicit.</summary>
    internal uint Device { get; set; }

    /// <summary>Gets or sets where the stream is in its lifetime.</summary>
    internal StreamState State { get; set; }

    /// <summary>Gets or sets the Core Audio cycle whose AudioTimeStamp this stream's callback receives; set at registration.</summary>
    internal CoreAudioCycle? Cycle { get; set; }

    /// <summary>Gets or sets the stream's latest registration in the mixer.</summary>
    internal MixerClaim? Claim { get; set; }

    /// <summary>Gets a value indicating whether the render thread is inside this stream's Chromium callback.</summary>
    internal bool InCallback => Claim?.InCallback ?? false;

    /// <summary>Gets the preallocated non-interleaved channel buffers Chromium's render callback fills.</summary>
    internal RenderBufferList Buffers { get; } = new(MaximumChannels, MaximumFrames);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Converter?.Dispose();
    }

    /// <inheritdoc />
    public void MixInto(Span<float> left, Span<float> right, long hostNanoseconds, long cycle)
    {
        // Called with the stream's claim held, so Chromium has not freed the callback's context.
        if (Source is not { } source || Cycle?.Time is not { } time)
        {
            return;
        }

        int frames = Math.Min(left.Length, right.Length);
        if (Converter is { } converter)
        {
            _ = converter.Pull(time.HostTime, frames);
            Add(left, right, converter.Left, converter.Right, frames, cycle);
            return;
        }

        int channels = (int)Math.Clamp(Format.ChannelsPerFrame, 1, 8);
        if (source.Render(time, Buffers, channels, frames) != 0)
        {
            return;
        }

        Add(left, right, Buffers.Channel(0), Buffers.Channel(channels > 1 ? 1 : 0), frames, cycle);
    }

    /// <summary>Creates a tracked stream for a new HAL output unit.</summary>
    /// <param name="unit">The real unit.</param>
    /// <returns>The tracked stream.</returns>
    internal static RedirectedStream Create(nint unit) => new(unit);

    /// <summary>Joins the mixer: the stream is added to the snapshot the render callback reads, on the given Core Audio cycle.</summary>
    /// <param name="core">The mixer core.</param>
    /// <param name="cycle">The Core Audio cycle of the mixer's output, whose AudioTimeStamp this stream's callback receives.</param>
    internal void Join(MixerCore core, CoreAudioCycle cycle)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(cycle);
        Cycle = cycle;
        Claim = core.Register(this);
        State = StreamState.Registered;
    }

    /// <summary>
    /// Leaves the mixer and returns only when the render thread is not inside this stream's Chromium callback and can never
    /// enter it again, keeping Core Audio's promise that no callback runs after a stop returns. Chromium frees the
    /// callback's context after that (AUHALStream::Close), so there is no timeout (see <see cref="MixerCore.Unregister"/>).
    /// </summary>
    /// <param name="core">The mixer core.</param>
    internal void Leave(MixerCore core)
    {
        ArgumentNullException.ThrowIfNull(core);
        core.Unregister(this);
        State = StreamState.Unregistered;
    }

    private void Add(Span<float> left, Span<float> right, ReadOnlySpan<float> first, ReadOnlySpan<float> second, int frames, long cycle)
    {
        for (int frame = 0; frame < frames; frame++)
        {
            left[frame] += first[frame];
            right[frame] += second[frame];
        }

        // Hands the pull to the audio diagnostics probe; a normal build has none.
        MacAudioDiagnostics.Probe?.OnPull(this, cycle, first[..frames], second[..frames]);
    }

    /// <summary>The input-scope stream format Chromium set.</summary>
    /// <param name="SampleRate">The sample rate.</param>
    /// <param name="Flags">The format flags.</param>
    /// <param name="ChannelsPerFrame">The channel count.</param>
    /// <param name="BitsPerChannel">The bits per sample.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct StreamFormat(double SampleRate, uint Flags, uint ChannelsPerFrame, uint BitsPerChannel);
}
