// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>What a recording takes (<see cref="IGstRecorder.Create"/>): the compositor's fixed video and the mixer's interleaved float audio.</summary>
/// <param name="Width">The video width in pixels.</param>
/// <param name="Height">The video height in pixels.</param>
/// <param name="FramesPerSecond">The frame rate the input caps declare.</param>
/// <param name="MaximumQueuedFrames">The video input's queued-frame limit; a write past it is refused.</param>
/// <param name="AudioSampleRate">The audio rate, such as 48000.</param>
/// <param name="AudioChannels">The audio channels; two (stereo) is the one layout the graph describes.</param>
public sealed record GstRecordingFormat(int Width, int Height, int FramesPerSecond, ulong MaximumQueuedFrames, int AudioSampleRate, int AudioChannels);
