// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// Routes every Chromium audio output stream into the browser audio mixer (from the approved interception design,
/// document-0b78de3410fd424d849566aebdb47c67). Before CefRuntime.Initialize it replaces the Chromium Embedded Framework
/// image's GOT entries for its AudioToolbox output calls (<see cref="IAudioToolbox.RedirectOutputUnits"/>), so Chromium's
/// HAL output units are configured but never started and their render callbacks
/// go to the mixer, for default and explicitly selected devices alike. The replacements stay installed until the process
/// exits. The one registered instance is the hooks' target: every call arrives already read into managed values, units and
/// render callbacks as handles only the toolbox reads, and a managed exception must not cross into Chromium, so each handler records what it cannot handle for the
/// main thread and lets the real function run. The mixer it feeds is the registered browser mixer's, got from the lookup
/// at each use once the hooks are installed.
/// </summary>
internal sealed class AudioOutputRedirection : IAudioUnitHookTarget
{
    private const string CefImageSuffix = "/Chromium Embedded Framework";
    private const uint HalOutputSubType = 0x6168616C;
    private const int ParameterError = -50;
    private readonly Lock _gate = new();
    private readonly Dictionary<Handle, RedirectedStream> _streams = [];
    private bool _installed;
    private int _replacedSlots;
    private int _unitsTracked;
    private int _startsRedirected;
    private int _startsForwarded;
    private int _disposals;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioOutputRedirection"/> class. Made only in the assembly's Register
    /// method.
    /// </summary>
    internal AudioOutputRedirection()
    {
    }

    /// <summary>Gets the CEF HAL output units still tracked.</summary>
    internal int TrackedUnits => CountTracked();

    /// <summary>Gets the redirection counters as text.</summary>
    internal string Report => Describe();

    // The registered mixer core once the hooks are installed, got from the lookup at each use.
    private IMixer? Mixer => _installed ? ServiceLookup.Get<IMixer>() : null;

    /// <inheritdoc />
    public bool Tracks(Handle unit) => Tracked(unit) is not null;

    /// <inheritdoc />
    public void OnCreated(Handle unit, uint subType)
    {
        if (subType != HalOutputSubType)
        {
            return;
        }

        try
        {
            lock (_gate)
            {
                _streams[unit] = new RedirectedStream(unit);
                _unitsTracked++;
            }

            ServiceLookup.Get<IAudioTrace>().Note($"tracked CEF HAL output unit {unit}");
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public bool OnRenderCallback(Handle unit, Handle? callback)
    {
        try
        {
            if (Tracked(unit) is not { } stream)
            {
                return false;
            }

            if (callback is null && stream.State == StreamState.Registered)
            {
                stream.Leave();
            }

            stream.Callback = callback;
            if (stream.State == StreamState.Created)
            {
                stream.State = StreamState.Configured;
            }

            return true;
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread; the real unit receives the callback.
            return false;
        }
    }

    /// <inheritdoc />
    public void OnChannelLabels(Handle unit, uint[] labels)
    {
        try
        {
            if (Tracked(unit) is { } stream)
            {
                stream.ChannelLabels = labels;
                ServiceLookup.Get<IAudioTrace>().Note($"unit {unit} channel labels [{string.Join(", ", labels)}]");
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public void OnStreamFormat(Handle unit, OutputUnitFormat format)
    {
        try
        {
            if (Tracked(unit) is not { } stream)
            {
                return;
            }

            bool restart = stream.State == StreamState.Registered && _installed;
            if (restart)
            {
                // A format change on a playing stream: stop pulling it, rebuild its converter, then pull it again.
                stream.Leave();
            }

            stream.Format = format;
            if (restart)
            {
                PrepareConverter(stream);
                stream.Join();
            }

            ServiceLookup.Get<IAudioTrace>().Note($"unit {unit} format {format.SampleRate} Hz, flags 0x{format.Flags:x}, {format.ChannelsPerFrame} channels, {format.BitsPerChannel} bits");
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// An output-only device reads as the mixer's rate, so Chromium renders its output at that rate and the stream reaches
    /// the mixer as rendered, sample for sample, with no conversion. A device that also has input (a headset) keeps its own
    /// rate, so Chromium's microphone parameters stay true; its output stream is converted as before.
    /// </remarks>
    public double OnNominalSampleRate(uint device, double rate, bool outputOnly) => outputOnly ? IMixer.SampleRate : rate;

    /// <inheritdoc />
    public void OnDevice(Handle unit, uint device)
    {
        try
        {
            if (Tracked(unit) is { } stream)
            {
                stream.Device = device;
                ServiceLookup.Get<IAudioTrace>().Note($"unit {unit} device {device}");
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public bool TryStart(Handle unit, out int status)
    {
        status = 0;
        try
        {
            RedirectedStream? stream = Tracked(unit);
            if (stream is not null && _installed)
            {
                if (!stream.Format.MatchesMixerLayout)
                {
                    Refuse($"A browser audio stream was not played or recorded: its format flags 0x{stream.Format.Flags:x} are not non-interleaved float.");
                    return true;
                }

                PrepareConverter(stream);
                Timed("start-before-register", unit, stream);
                stream.Join();
                Timed("start-after-register", unit, stream);
                lock (_gate)
                {
                    _startsRedirected++;
                }

                ServiceLookup.Get<IAudioTrace>().Note($"redirected start of unit {unit} (device {stream.Device}, {stream.Format.SampleRate} Hz)");
                return true;
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
            status = ParameterError;
            return true;
        }

        if (Tracked(unit) is not null)
        {
            lock (_gate)
            {
                _startsForwarded++;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public bool TryStop(Handle unit, out int status)
    {
        status = 0;
        try
        {
            if (Tracked(unit) is not { } stream)
            {
                return false;
            }

            Timed("stop-before-unregister", unit, stream);
            stream.Leave();
            Timed("stop-after-unregister", unit, stream);
            ServiceLookup.Get<IAudioTrace>().Note($"redirected stop of unit {unit}");
            return true;
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
            status = ParameterError;
            return true;
        }
    }

    /// <inheritdoc />
    public void OnDisposing(Handle unit)
    {
        try
        {
            if (Tracked(unit) is not { } stream)
            {
                return;
            }

            stream.Leave();
            Timed("dispose", unit, stream);
            lock (_gate)
            {
                _streams.Remove(unit);
                _disposals++;
            }

            // Unregister has returned, so the render thread is not inside this stream's callback and never enters it again.
            stream.Dispose();
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <summary>
    /// Replaces the CEF image's GOT entries for the redirected AudioToolbox calls, once per process, while no CEF audio
    /// unit exists. The registered browser mixer, already started, pulls every redirected stream on the registered Core
    /// Audio cycle of its output.
    /// </summary>
    internal void Install()
    {
        if (_installed)
        {
            throw new InvalidOperationException("Browser audio redirection is already installed in this process.");
        }

        _installed = true;
        foreach (ReboundImport import in ServiceLookup.Get<IAudioToolbox>().RedirectOutputUnits(CefImageSuffix, this))
        {
            _replacedSlots++;
            ServiceLookup.Get<IAudioTrace>().Note($"replaced {import.Symbol} {import.Detail}");
        }
    }

    private string Describe()
    {
        lock (_gate)
        {
            return $"slots replaced={_replacedSlots}, CEF HAL units tracked in total={_unitsTracked}, still tracked={_streams.Count}, starts redirected={_startsRedirected}, real starts of CEF units={_startsForwarded}, disposals={_disposals}";
        }
    }

    private int CountTracked()
    {
        lock (_gate)
        {
            return _streams.Count;
        }
    }

    /// <summary>Hands a timed control-thread event to the audio diagnostics probe; a normal run's does nothing.</summary>
    /// <param name="what">The event.</param>
    /// <param name="unit">The HAL output unit.</param>
    /// <param name="stream">The unit's stream, or null.</param>
    private void Timed(string what, Handle unit, RedirectedStream? stream) => ServiceLookup.Get<ICoreAudioProbe>().OnControl(what, unit, stream, Mixer);

    private void PrepareConverter(RedirectedStream stream)
    {
        // Control thread, stream not being pulled: build the converter for the current format, or reset the existing one.
        if (!StreamRateConverter.IsNeeded(stream))
        {
            stream.Converter?.Dispose();
            stream.Converter = null;
            return;
        }

        if (stream.Converter is { } existing && Math.Abs(existing.SourceRate - stream.Format.SampleRate) < 0.5 && existing.Channels == stream.Format.ChannelsPerFrame)
        {
            existing.Reset();
            return;
        }

        stream.Converter?.Dispose();
        stream.Converter = StreamRateConverter.Create(stream);
        if (stream.Converter.UnknownLayout is { } layout)
        {
            Refuse($"A browser audio stream's channel layout is not understood ({layout}); its first two channels are played as left and right.");
        }

        ServiceLookup.Get<IAudioTrace>().Note($"converter for device {stream.Device}: {stream.Format.SampleRate} Hz, {stream.Format.ChannelsPerFrame} channels, resamples={stream.Converter.Resamples}, prime leading/trailing={stream.Converter.PrimeLeadingFrames}/{stream.Converter.PrimeTrailingFrames}");
    }

    private RedirectedStream? Tracked(Handle unit)
    {
        lock (_gate)
        {
            return _streams.GetValueOrDefault(unit);
        }
    }

    private bool Record(Exception error) => Mixer is { } owner && owner.Failures.Record(CallbackSites.Redirection, error);

    private void Refuse(string message) => _ = Mixer?.Failures.Record(CallbackSites.Redirection, new RedirectionException(message));
}
