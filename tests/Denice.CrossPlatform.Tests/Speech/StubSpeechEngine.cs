// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The test-only speech engine behind the production Linux speech bridge: one voice, "DENICE Stub", whose speech is
/// <see cref="StubSpeechPlan"/>'s tone. It delivers each utterance synchronously, in order: every word's position, then the
/// samples in <see cref="ChunkFrames"/>-sample chunks, then the end. Only tests create it; no product build can reach it.
/// </summary>
internal sealed class StubSpeechEngine : ISpeechEngine
{
    /// <summary>The voice's name.</summary>
    internal const string VoiceName = "DENICE Stub";

    /// <summary>The voice's language.</summary>
    internal const string VoiceLanguage = "en-US";

    /// <summary>The samples per delivered chunk.</summary>
    internal const int ChunkFrames = 4800;

    private readonly Lock _gate = new();
    private readonly List<StubSpeechPlan> _plans = [];
    private readonly List<SpeechRequest> _requests = [];
    private int _cancels;
    private volatile bool _disposed;

    /// <inheritdoc />
    public IReadOnlyList<SpeechVoice> Voices { get; } = [new SpeechVoice(VoiceName, VoiceLanguage)];

    /// <summary>Gets the plan of each utterance spoken, in speak order.</summary>
    internal IReadOnlyList<StubSpeechPlan> Plans
    {
        get
        {
            lock (_gate)
            {
                return [.. _plans];
            }
        }
    }

    /// <summary>Gets every request, in speak order.</summary>
    internal IReadOnlyList<SpeechRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>Gets the times the bridge cancelled the engine.</summary>
    internal int Cancels => Volatile.Read(ref _cancels);

    /// <summary>Gets a value indicating whether the engine was released.</summary>
    internal bool Disposed => _disposed;

    /// <inheritdoc />
    public void Speak(SpeechRequest request, SpeechUtterance utterance)
    {
        ArgumentNullException.ThrowIfNull(utterance);
        StubSpeechPlan plan;
        try
        {
            plan = StubSpeechPlan.Create(request.Text);
        }
        catch (ArgumentException error)
        {
            utterance.OnError(error.Message);
            return;
        }

        lock (_gate)
        {
            _plans.Add(plan);
            _requests.Add(request);
        }

        foreach (StubSpeechPlan.Word word in plan.Words)
        {
            utterance.OnWord(word.FirstFrame, word.CharIndex, word.Length);
        }

        for (int start = 0; start < plan.Pcm.Length; start += ChunkFrames)
        {
            utterance.OnSamples(plan.Pcm.AsSpan(start, Math.Min(ChunkFrames, plan.Pcm.Length - start)), MixerCore.SampleRate);
        }

        utterance.OnEnd();
    }

    /// <inheritdoc />
    public void Cancel() => Interlocked.Increment(ref _cancels);

    /// <inheritdoc />
    public void Dispose() => _disposed = true;
}
