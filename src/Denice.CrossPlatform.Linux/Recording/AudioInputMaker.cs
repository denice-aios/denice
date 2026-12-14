// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native.Hardware.Recording;
using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.Linux.Recording;

/// <summary>Makes the recorder's audio track input over a recording's audio input.</summary>
/// <param name="recording">The recording (<see cref="Native.Hardware.Recording.IGstRecorder.Create"/>).</param>
/// <returns>The input.</returns>
internal delegate IAudioTrackInput AudioInputMaker(IGstRecording recording);
