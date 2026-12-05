// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Denice.Composition;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// One Chromium output stream the redirection has taken over, with what the mixer needs to pull its samples, as plain
/// state. Chromium's render callback is kept as its <see cref="AudioRenderCallback"/> and pulled through
/// <see cref="IAudioToolbox.Render"/> into the stream's pinned channel buffers, so the stream holds no pointers. The mixer
/// pulls it through a <see cref="RedirectedSourceMaker"/> source made when it first joins.
/// </summary>
internal sealed class RedirectedStream : IDisposable
{
    private const int MaximumFrames = 4096;
    private const int MaximumChannels = 8;
    private StrongBox<AudioRenderCallback>? _callback;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="RedirectedStream"/> class for a new HAL output unit.</summary>
    /// <param name="unit">The real unit.</param>
    internal RedirectedStream(nint unit)
    {
        Unit = unit;
    }

    /// <summary>Gets the largest frame count one pull may request.</summary>
    internal static int FrameCapacity => MaximumFrames;

    /// <summary>Gets the real, never-started HAL output unit Chromium created.</summary>
    internal nint Unit { get; }

    /// <summary>
    /// Gets or sets Chromium's render callback, which it passed with kAudioUnitProperty_SetRenderCallback; null until
    /// Chromium sets one, or after it removes it. It is swapped whole, so the render thread never reads half of one.
    /// </summary>
    internal AudioRenderCallback? Callback
    {
        get => Volatile.Read(ref _callback)?.Value;
        set => Volatile.Write(ref _callback, value is { } callback ? new StrongBox<AudioRenderCallback>(callback) : null);
    }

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

    /// <summary>
    /// Render thread, with the stream's claim held so Chromium has not freed the callback's context: pulls the stream's
    /// frames for the Core Audio cycle in progress and adds them to the mix.
    /// </summary>
    /// <param name="left">The left mix.</param>
    /// <param name="right">The right mix.</param>
    /// <param name="cycle">The mixer cycle.</param>
    internal void MixInto(Span<float> left, Span<float> right, long cycle)
    {
        if (Callback is not { } callback || ServiceLookup.Get<CoreAudioCycle>().Time is not { } time)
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
        if (ServiceLookup.Get<IAudioToolbox>().Render(callback, time, Buffers, channels, frames) != 0)
        {
            return;
        }

        Add(left, right, Buffers.Channel(0), Buffers.Channel(channels > 1 ? 1 : 0), frames, cycle);
    }

    /// <summary>
    /// Joins the mixer: the stream's source is added to the snapshot the render callback reads, on the registered Core Audio
    /// cycle. Joining while joined changes nothing.
    /// </summary>
    /// <param name="core">The mixer core.</param>
    internal void Join(MixerCore core)
    {
        ArgumentNullException.ThrowIfNull(core);

        // The stream keeps one source for its lifetime, made when it first joins, so the mixer finds it again by reference.
        Claim = core.Register(Claim?.Source ?? ServiceLookup.Get<RedirectedSourceMaker>()(this));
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
        if (Claim is { } claim)
        {
            core.Unregister(claim.Source);
        }

        State = StreamState.Unregistered;
    }

    private void Add(Span<float> left, Span<float> right, ReadOnlySpan<float> first, ReadOnlySpan<float> second, int frames, long cycle)
    {
        for (int frame = 0; frame < frames; frame++)
        {
            left[frame] += first[frame];
            right[frame] += second[frame];
        }

        // Hands the pull to the audio diagnostics probe; a normal run's does nothing.
        ServiceLookup.Get<ICoreAudioProbe>().OnPull(this, cycle, first[..frames], second[..frames]);
    }

    /// <summary>The input-scope stream format Chromium set.</summary>
    /// <param name="SampleRate">The sample rate.</param>
    /// <param name="Flags">The format flags.</param>
    /// <param name="ChannelsPerFrame">The channel count.</param>
    /// <param name="BitsPerChannel">The bits per sample.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct StreamFormat(double SampleRate, uint Flags, uint ChannelsPerFrame, uint BitsPerChannel);
}
