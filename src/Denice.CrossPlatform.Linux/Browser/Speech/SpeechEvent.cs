// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>One chrome.ttsEngine event the mix has reached, waiting to be pushed to the extension.</summary>
/// <param name="Type">The event type: start, word, pause, resume, end or error.</param>
/// <param name="CharIndex">The UTF-16 index in the utterance text it refers to.</param>
/// <param name="Length">The word's UTF-16 length (word events only).</param>
/// <param name="Message">The failure (error events only).</param>
/// <param name="Observed">The host time in milliseconds at which the bridge saw the mix reach it.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SpeechEvent(string Type, int CharIndex, int? Length, string? Message, double Observed);
