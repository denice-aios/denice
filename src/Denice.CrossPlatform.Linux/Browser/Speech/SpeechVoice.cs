// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>A voice a speech engine offers.</summary>
/// <param name="Name">The voice's name, as the page lists it.</param>
/// <param name="Language">Its BCP 47 language tag.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SpeechVoice(string Name, string Language);
