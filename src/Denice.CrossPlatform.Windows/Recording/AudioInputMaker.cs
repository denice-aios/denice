// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Windows.Recording;

/// <summary>Makes the MP4's AAC track input (<see cref="WindowsAudioInput"/>) over an encoder's native write and end;
/// registered in Windows's <c>PlatformServices.Register</c>.</summary>
/// <param name="write">Writes interleaved 16-bit stereo samples: the samples, their frame count and their first sample position.</param>
/// <param name="end">Ends the encoder's audio stream after its last block.</param>
/// <returns>The input.</returns>
internal delegate IAudioTrackInput AudioInputMaker(Action<short[], int, long> write, Action end);
