// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>One utterance for a speech engine, as Chromium's speechSynthesis gives it.</summary>
/// <param name="Id">The utterance's number from the extension.</param>
/// <param name="Text">The text.</param>
/// <param name="Voice">The voice's name.</param>
/// <param name="Language">The language tag.</param>
/// <param name="Rate">The speaking rate, 1 for normal.</param>
/// <param name="Pitch">The pitch, 1 for normal.</param>
/// <param name="Volume">The volume, from 0 to 1.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SpeechRequest(int Id, string Text, string Voice, string Language, double Rate, double Pitch, double Volume);
