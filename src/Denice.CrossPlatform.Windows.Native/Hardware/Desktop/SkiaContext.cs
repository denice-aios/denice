// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.CrossPlatform.Windows.Native.Hardware.Desktop;

/// <summary>
/// A Skia GPU context on ANGLE as callers hold it: its <see cref="SkiaGpuState"/>, which only this assembly reads.
/// <see cref="ISkiaGpu.Create"/> makes it and <see cref="ISkiaGpu"/> takes it back.
/// </summary>
/// <param name="Value">The context's state.</param>
internal sealed record SkiaContext(SkiaGpuState Value) : Handle<SkiaGpuState>(Value);
