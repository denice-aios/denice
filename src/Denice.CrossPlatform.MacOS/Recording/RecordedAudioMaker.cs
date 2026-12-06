// Copyright (c) Denice.ai. All rights reserved.

using Denice.Desktop.Recording;

namespace Denice.CrossPlatform.MacOS.Recording;

/// <summary>Makes the recorder's view of an MP4's AAC track (<see cref="RecordedAudio"/>); registered, so it is made only in Register.</summary>
/// <param name="state">The track's state.</param>
/// <returns>The track input.</returns>
internal delegate IAudioTrackInput RecordedAudioMaker(RecordedAudioState state);
