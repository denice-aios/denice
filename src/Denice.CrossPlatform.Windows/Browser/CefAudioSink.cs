// Copyright (c) Denice.ai. All rights reserved.

using Denice.Composition;
using Denice.CrossPlatform.Audio;
using Denice.CrossPlatform.Windows.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The mixer side of libcef.dll's redirected audio (<see cref="ICefAudioImports.Redirect"/>): its clients are made by the
/// registered <see cref="RedirectedClientMaker"/>, page speech enters the started mixer core's speech queue, failures and
/// refusals are recorded on the mixer core's recorder (<see cref="IRedirectionFailures"/>), and the trace is
/// <see cref="IAudioTrace"/>'s. It holds nothing: the mixer core and the clock come from the lookup.
/// </summary>
internal sealed class CefAudioSink : ICefAudioSink
{
    // A mixer period at the mixer's rate: SAPI's Write returns once all but this much of the queued speech has played.
    private const int PeriodFrames = 480;

    /// <summary>Initializes a new instance of the <see cref="CefAudioSink"/> class.</summary>
    internal CefAudioSink()
    {
    }

    /// <inheritdoc />
    public int SampleRate => IMixer.SampleRate;

    /// <inheritdoc />
    public bool IsTracing => ServiceLookup.Get<IAudioTrace>().IsOn;

    /// <inheritdoc />
    public IRedirectedRenderClient OpenRenderClient(string device) => ServiceLookup.Get<RedirectedClientMaker>()(device);

    /// <inheritdoc />
    public void WriteSpeech(ReadOnlySpan<short> samples)
    {
        float[] speech = new float[samples.Length];
        for (int frame = 0; frame < samples.Length; frame++)
        {
            speech[frame] = PcmMath.S16ToFloat(samples[frame]);
        }

        IMixer mixer = ServiceLookup.Get<IMixer>();
        TimeProvider clock = ServiceLookup.Get<TimeProvider>();
        long end = mixer.SpeechFramesQueued + speech.Length;
        mixer.QueueSpeech(speech);
        ServiceLookup.Get<IAudioTrace>().Count("SAPI speech frames written", speech.Length);
        long started = clock.GetTimestamp();
        while (mixer.SpeechFramesDone < end - PeriodFrames && clock.GetElapsedTime(started) < TimeSpan.FromSeconds(5))
        {
            Task.Delay(TimeSpan.FromMilliseconds(1), clock).GetAwaiter().GetResult();
        }
    }

    /// <inheritdoc />
    public void Refuse(string message) => ServiceLookup.Get<IRedirectionFailures>().Report(message);

    /// <inheritdoc />
    public bool Record(Exception failure) => ServiceLookup.Get<IRedirectionFailures>().Record(failure);

    /// <inheritdoc />
    public void Note(string text) => ServiceLookup.Get<IAudioTrace>().Note(text);

    /// <inheritdoc />
    public void Count(string counter, long amount) => ServiceLookup.Get<IAudioTrace>().Count(counter, amount);
}
