// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>A recording's GStreamer graph as <see cref="IGstRecorder.Create"/> hands it out.</summary>
/// <param name="Value">The graph.</param>
internal sealed record GstRecording(GstRecordingGraph Value) : Handle<GstRecordingGraph>(Value);
