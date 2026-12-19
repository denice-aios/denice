// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// A Media Foundation MP4 sink writer as callers hold it: its <see cref="SinkWriterState"/>, which only this assembly
/// reads. <see cref="ISinkWriter"/> makes it and takes it back.
/// </summary>
/// <param name="Value">The writer's state.</param>
internal sealed record Mp4Writer(SinkWriterState Value) : Handle<SinkWriterState>(Value);
