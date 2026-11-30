// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;
using Denice.CrossPlatform.Browser;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The stub speech engine's deterministic speech for one utterance, at the mixer rate: every whitespace-separated word of
/// the text is one 440 Hz square-wave burst of <see cref="WordFrames"/> 16-bit mono samples at ±<see cref="Amplitude"/>, and
/// consecutive words are separated by <see cref="GapFrames"/> samples of exact silence (none after the last word). Every
/// tone sample is non-zero, so the mixed output's non-zero samples count and name the stub's samples exactly. The events
/// the engine reports are tied to samples: start to frame 0, each word to its first frame, end to the last frame.
/// </summary>
internal sealed class StubSpeechPlan
{
    /// <summary>The frames of each word's tone (200 ms at 48 kHz).</summary>
    internal const int WordFrames = 9600;

    /// <summary>The silent frames between words (100 ms at 48 kHz).</summary>
    internal const int GapFrames = 4800;

    /// <summary>The square wave's 16-bit amplitude (about 0.2 of full scale).</summary>
    internal const short Amplitude = 6554;

    /// <summary>The square wave's frequency.</summary>
    internal const int Hertz = 440;

    private StubSpeechPlan(string text, IReadOnlyList<Word> words, short[] pcm, IReadOnlyList<Event> events)
    {
        Text = text;
        Words = words;
        Pcm = pcm;
        Samples = [.. pcm.Select(sample => sample / 32768f)];
        Events = events;
    }

    /// <summary>Gets the mixer's float value of the tone's positive peak.</summary>
    internal static float Peak => Amplitude / 32768f;

    /// <summary>Gets the utterance text.</summary>
    internal string Text { get; }

    /// <summary>Gets the words in order.</summary>
    internal IReadOnlyList<Word> Words { get; }

    /// <summary>Gets the 16-bit mono samples the engine delivers, at the mixer rate.</summary>
    internal short[] Pcm { get; }

    /// <summary>Gets the same samples as the mixer plays them.</summary>
    internal float[] Samples { get; }

    /// <summary>Gets the sample-tied events in sample order: start, one word per word, end.</summary>
    internal IReadOnlyList<Event> Events { get; }

    /// <summary>Gets the tone (non-zero) frames of the whole utterance.</summary>
    internal int ToneFrames => Words.Count * WordFrames;

    /// <summary>Builds the plan of a text with at least one word.</summary>
    /// <param name="text">The utterance text.</param>
    /// <returns>The plan.</returns>
    internal static StubSpeechPlan Create(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var words = new List<Word>();
        int index = 0;
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                index++;
                continue;
            }

            int start = index;
            while (index < text.Length && !char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            words.Add(new Word(start, index - start, words.Count * (WordFrames + GapFrames)));
        }

        if (words.Count == 0)
        {
            throw new ArgumentException("The stub engine speaks only text with at least one word.", nameof(text));
        }

        var pcm = new short[(words.Count * WordFrames) + ((words.Count - 1) * GapFrames)];
        var events = new List<Event> { new("start", 0, null, 0) };
        foreach (Word word in words)
        {
            for (int frame = 0; frame < WordFrames; frame++)
            {
                pcm[word.FirstFrame + frame] = ToneSample(frame);
            }

            events.Add(new Event("word", word.CharIndex, word.Length, word.FirstFrame));
        }

        events.Add(new Event("end", text.Length, null, pcm.Length - 1));
        return new StubSpeechPlan(text, words, pcm, events);
    }

    /// <summary>The square wave's sample at a frame of its word: positive for the first half of each period.</summary>
    /// <param name="frame">The frame within the word.</param>
    /// <returns>The sample.</returns>
    internal static short ToneSample(int frame) => (frame * 2L * Hertz / MixerCore.SampleRate) % 2 == 0 ? Amplitude : (short)-Amplitude;

    /// <summary>One word of the text.</summary>
    /// <param name="CharIndex">Its first character's index in the text.</param>
    /// <param name="Length">Its length in characters.</param>
    /// <param name="FirstFrame">The plan frame of its first tone sample.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Word(int CharIndex, int Length, int FirstFrame);

    /// <summary>One event the engine's speech carries.</summary>
    /// <param name="Type">The chrome.ttsEngine event type: start, word or end.</param>
    /// <param name="CharIndex">The event's character index.</param>
    /// <param name="Length">The word's length (word events only).</param>
    /// <param name="Frame">The plan frame whose mixing makes it due.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Event(string Type, int CharIndex, int? Length, int Frame);
}
