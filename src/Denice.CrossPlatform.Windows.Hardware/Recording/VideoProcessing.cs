// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// A device's hardware video processing as callers hold it: its <see cref="VideoProcessorState"/>, which only this
/// assembly reads. <see cref="IGpuDevice.CreateVideoProcessor"/> makes it and <see cref="IVideoProcessor"/> takes it back.
/// </summary>
/// <param name="Value">The processing's state.</param>
internal sealed record VideoProcessing(VideoProcessorState Value) : Handle<VideoProcessorState>(Value);
