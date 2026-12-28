// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// libcef.dll's WINMM wave-out imports, redirected: every wave-out handle Chromium opens is a DENICE source the mixer
/// pulls, so Chromium's linear wave-out fallback never reaches a device. A write returns once the source has room for
/// about two more buffers; the native owner then marks the header done and signals the handle's event. Expected opens: 0.
/// The replacements, the handle numbers and the WAVEHDR are the native owner's (<see cref="ICefAudioImports.Redirect"/>);
/// this class is their target, made once per process with the redirection, and keys each source by the handle the owner
/// made for it. Each source is made by the registered <see cref="WaveOutSourceMaker"/>; the started mixer core and the
/// clock come from the lookup.
/// </summary>
internal sealed class WaveOutRedirection : IWaveOutTarget
{
    private const uint Ok = 0;
    private const uint BadFormat = 32;
    private const uint InvalidHandle = 5;
    private const uint FormatQuery = 0x1;
    private readonly Lock _gate = new();
    private readonly Dictionary<Handle, WaveOutSource> _sources = [];

    /// <summary>Initializes a new instance of the <see cref="WaveOutRedirection"/> class.</summary>
    internal WaveOutRedirection()
    {
    }

    /// <inheritdoc />
    public uint DeviceCount()
    {
        ServiceLookup.Get<IAudioTrace>().Count("waveOutGetNumDevs");
        return 1;
    }

    /// <inheritdoc />
    public uint Open(Handle stream, uint device, WaveFormat format, uint flags)
    {
        ServiceLookup.Get<IAudioTrace>().Note($"waveOutOpen device {device} flags 0x{flags:x}: {format.Describe()}");
        if (!format.IsMixable(IMixer.SampleRate))
        {
            // Mixing another rate or layout unconverted would play it wrongly, so the stream is refused and reported.
            ServiceLookup.Get<IRedirectionFailures>().Report($"Chromium opened a wave-out stream DENICE cannot mix ({format.Describe()}); it was refused.");
            return BadFormat;
        }

        if ((flags & FormatQuery) != 0)
        {
            return Ok;
        }

        ServiceLookup.Get<IAudioTrace>().Count("waveOutOpen (redirected)");
        WaveOutSource source = ServiceLookup.Get<WaveOutSourceMaker>()(format.Channels, format.Bits);
        lock (_gate)
        {
            _sources[stream] = source;
        }

        source.Join();
        return Ok;
    }

    /// <inheritdoc />
    public uint Write(Handle stream, ReadOnlySpan<byte> data)
    {
        if (Find(stream) is not { } source)
        {
            return InvalidHandle;
        }

        source.Queue(data);
        return Ok;
    }

    /// <inheritdoc />
    public uint Reset(Handle stream)
    {
        Find(stream)?.Ring.RequestFlush();
        return Ok;
    }

    /// <inheritdoc />
    public uint Pause(Handle stream) => SetPaused(stream, paused: true);

    /// <inheritdoc />
    public uint Restart(Handle stream) => SetPaused(stream, paused: false);

    /// <inheritdoc />
    public uint Close(Handle stream)
    {
        try
        {
            WaveOutSource? removed;
            lock (_gate)
            {
                _ = _sources.Remove(stream, out removed);
            }

            // Disposed inside the guard, so a failure leaving the mixer is recorded, never thrown into Chromium's close.
            using (removed)
            {
                if (removed is not null)
                {
                    // Out of the mix first, so the count noted is final.
                    removed.Leave();
                    ServiceLookup.Get<IAudioTrace>().Note($"waveOutClose: frames mixed {removed.Ring.Mixed}");
                }
            }
        }
        catch (Exception error) when (ServiceLookup.Get<IRedirectionFailures>().Record(error))
        {
            // Recorded for the main thread: a managed exception must not cross into Chromium.
        }

        return Ok;
    }

    private uint SetPaused(Handle stream, bool paused)
    {
        if (Find(stream) is { } source)
        {
            source.Paused = paused;
        }

        return Ok;
    }

    private WaveOutSource? Find(Handle stream)
    {
        lock (_gate)
        {
            return _sources.GetValueOrDefault(stream);
        }
    }
}
