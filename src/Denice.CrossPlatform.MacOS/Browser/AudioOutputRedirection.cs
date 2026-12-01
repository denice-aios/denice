// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Browser;
using Denice.CrossPlatform.MacOS.Native;
using Denice.Desktop;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.MacOS.Browser;

/// <summary>
/// Routes every Chromium audio output stream into the browser audio mixer (from the approved interception design,
/// document-0b78de3410fd424d849566aebdb47c67). Before CefRuntime.Initialize it replaces the Chromium Embedded Framework
/// image's GOT entries for its AudioToolbox output calls (<see cref="IAudioToolbox.RedirectionHooks"/>, rebound by
/// <see cref="IImagePatcher"/>), so Chromium's HAL output units are configured but never started and their render callbacks
/// go to the mixer, for default and explicitly selected devices alike. The replacements stay installed until the process
/// exits. The one instance is the hooks' target: every call arrives already translated from its native arguments, and a
/// managed exception must not cross into Chromium, so each handler records what it cannot handle for the main thread and
/// lets the real function run.
/// </summary>
internal sealed class AudioOutputRedirection : IAudioUnitHookTarget
{
    private const string CefImageSuffix = "/Chromium Embedded Framework";
    private const uint HalOutputSubType = 0x6168616C;
    private const int ParameterError = -50;
    private static readonly IAudioToolbox Toolbox = AudioToolbox.Shared;
    private static readonly AudioOutputRedirection Instance = new();
    private readonly Lock _gate = new();
    private readonly Dictionary<nint, RedirectedStream> _streams = [];
    private MixerCore? _mixer;
    private CoreAudioCycle? _cycle;
    private int _replacedSlots;
    private int _unitsTracked;
    private int _startsRedirected;
    private int _startsForwarded;
    private int _disposals;

    private AudioOutputRedirection()
    {
    }

    /// <summary>Gets the CEF HAL output units still tracked.</summary>
    internal static int TrackedUnits => Instance.CountTracked();

    /// <summary>Gets the redirection counters as text.</summary>
    internal static string Report => Instance.Describe();

    /// <inheritdoc />
    public bool Tracks(nint unit) => Tracked(unit) is not null;

    /// <inheritdoc />
    public void OnCreated(nint unit, uint subType)
    {
        if (subType != HalOutputSubType)
        {
            return;
        }

        try
        {
            lock (_gate)
            {
                _streams[unit] = RedirectedStream.Create(unit);
                _unitsTracked++;
            }

            AudioTrace.Note($"tracked CEF HAL output unit 0x{unit:x}");
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public bool OnRenderCallback(nint unit, AudioRenderCallback callback)
    {
        try
        {
            if (Tracked(unit) is not { } stream)
            {
                return false;
            }

            if (callback.Procedure == 0 && stream.State == StreamState.Registered)
            {
                Leave(stream);
            }

            stream.Source = callback.Procedure == 0 ? null : Toolbox.Source(callback);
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
    public void OnChannelLabels(nint unit, uint[] labels)
    {
        try
        {
            if (Tracked(unit) is { } stream)
            {
                stream.ChannelLabels = labels;
                AudioTrace.Note($"unit 0x{unit:x} channel labels [{string.Join(", ", labels)}]");
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public void OnStreamFormat(nint unit, AudioStreamFormat format)
    {
        try
        {
            if (Tracked(unit) is not { } stream)
            {
                return;
            }

            bool restart = stream.State == StreamState.Registered && _mixer is not null;
            if (restart)
            {
                // A format change on a playing stream: stop pulling it, rebuild its converter, then pull it again.
                Leave(stream);
            }

            stream.Format = new RedirectedStream.StreamFormat(format.SampleRate, format.Flags, format.Channels, format.Bits);
            if (restart)
            {
                PrepareConverter(stream);
                Join(stream);
            }

            AudioTrace.Note($"unit 0x{unit:x} format {format.SampleRate} Hz, flags 0x{format.Flags:x}, {format.Channels} channels, {format.Bits} bits");
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public void OnDevice(nint unit, uint device)
    {
        try
        {
            if (Tracked(unit) is { } stream)
            {
                stream.Device = device;
                AudioTrace.Note($"unit 0x{unit:x} device {device}");
            }
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <inheritdoc />
    public bool TryStart(nint unit, out int status)
    {
        status = 0;
        try
        {
            RedirectedStream? stream = Tracked(unit);
            if (stream is not null && _mixer is not null)
            {
                if (stream.Format.Flags != AudioStreamFormat.FloatNonInterleavedFlags)
                {
                    Refuse($"A browser audio stream was not played or recorded: its format flags 0x{stream.Format.Flags:x} are not non-interleaved float.");
                    return true;
                }

                PrepareConverter(stream);
                Timed("start-before-register", unit, stream);
                Join(stream);
                Timed("start-after-register", unit, stream);
                lock (_gate)
                {
                    _startsRedirected++;
                }

                AudioTrace.Note($"redirected start of unit 0x{unit:x} (device {stream.Device}, {stream.Format.SampleRate} Hz)");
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
    public bool TryStop(nint unit, out int status)
    {
        status = 0;
        try
        {
            if (Tracked(unit) is not { } stream)
            {
                return false;
            }

            Timed("stop-before-unregister", unit, stream);
            Leave(stream);
            Timed("stop-after-unregister", unit, stream);
            AudioTrace.Note($"redirected stop of unit 0x{unit:x}");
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
    public void OnDisposing(nint unit)
    {
        try
        {
            if (Tracked(unit) is not { } stream)
            {
                return;
            }

            Leave(stream);
            Timed("dispose", unit, stream);
            lock (_gate)
            {
                _streams.Remove(unit);
                _disposals++;
            }

            // Unregister has returned, so the render thread is not inside this stream's callback and never enters it again.
            stream.State = StreamState.Disposed;
            stream.Dispose();
        }
        catch (Exception error) when (Record(error))
        {
            // Recorded for the main thread.
        }
    }

    /// <summary>
    /// Replaces the CEF image's GOT entries for the redirected AudioToolbox calls, once per process, while no CEF audio
    /// unit exists.
    /// </summary>
    /// <param name="target">The started mixer core that will pull every redirected stream.</param>
    /// <param name="renderCycle">The Core Audio cycle of the mixer's output, whose AudioTimeStamp the redirected streams receive.</param>
    internal static void Install(MixerCore target, CoreAudioCycle renderCycle) => Instance.InstallHooks(target, renderCycle);

    private void InstallHooks(MixerCore target, CoreAudioCycle renderCycle)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(renderCycle);
        if (_mixer is not null)
        {
            throw new InvalidOperationException("Browser audio redirection is already installed in this process.");
        }

        _mixer = target;
        _cycle = renderCycle;
        IReadOnlyDictionary<string, nint> replacements = Toolbox.RedirectionHooks(this);
        IReadOnlyList<ReboundSlot> slots = MacImagePatcher.Shared.RebindImage(CefImageSuffix, replacements)
            ?? throw new InvalidOperationException("The Chromium Embedded Framework image is not loaded.");
        foreach (ReboundSlot slot in slots)
        {
            _replacedSlots++;
            AudioTrace.Note($"replaced {slot.Name} at 0x{slot.Slot:x} (was 0x{slot.Original:x})");
        }

        if (_replacedSlots != replacements.Count)
        {
            throw new InvalidOperationException($"The CEF image had {_replacedSlots} of {replacements.Count} redirected GOT entries.");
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

    /// <summary>Hands a timed control-thread event to the audio diagnostics probe; a normal build has none.</summary>
    /// <param name="what">The event.</param>
    /// <param name="unit">The HAL output unit.</param>
    /// <param name="stream">The unit's stream, or null.</param>
    private void Timed(string what, nint unit, RedirectedStream? stream) => MacAudioDiagnostics.Probe?.OnControl(what, unit, stream, _mixer);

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

        AudioTrace.Note($"converter for device {stream.Device}: {stream.Format.SampleRate} Hz, {stream.Format.ChannelsPerFrame} channels, resamples={stream.Converter.Resamples}, prime leading/trailing={stream.Converter.PrimeLeadingFrames}/{stream.Converter.PrimeTrailingFrames}");
    }

    private RedirectedStream? Tracked(nint unit)
    {
        lock (_gate)
        {
            return _streams.GetValueOrDefault(unit);
        }
    }

    private void Join(RedirectedStream stream) => stream.Join(_mixer!, _cycle!);

    private void Leave(RedirectedStream stream)
    {
        if (_mixer is { } core)
        {
            stream.Leave(core);
        }
    }

    private bool Record(Exception error) => _mixer is { } owner && owner.Failures.Record(CallbackSites.Redirection, error);

    private void Refuse(string message) => _ = _mixer?.Failures.Record(CallbackSites.Redirection, new RedirectionException(message));
}
