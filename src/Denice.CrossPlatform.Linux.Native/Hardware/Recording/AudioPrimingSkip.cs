// Copyright (c) Denice.ai. All rights reserved.

using Microsoft.Win32.SafeHandles;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>
/// Skips the AAC encoder's start delay in a finished recording through its open descriptor, before the recording graph
/// closes it. Registered in <see cref="Registration.Register"/> as <see cref="Mp4AudioPriming.Skip(SafeFileHandle, int, int)"/>,
/// so a test whose recording file is a fake descriptor replaces it on its layer.
/// </summary>
/// <param name="file">The finished MP4, open for reading and writing.</param>
/// <param name="frames">The encoder's delay in audio frames.</param>
/// <param name="sampleRate">The audio rate the frames count at.</param>
internal delegate void AudioPrimingSkip(SafeFileHandle file, int frames, int sampleRate);
