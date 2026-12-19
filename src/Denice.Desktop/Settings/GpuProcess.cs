// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Settings;

/// <summary>Where the web engine's graphics (GPU) process runs (setting <c>webengine.gpuProcess</c>).</summary>
internal enum GpuProcess
{
    /// <summary>Inside Denice's own process (<c>in-process</c>).</summary>
    InProcess,

    /// <summary>As its own process (<c>own-process</c>, the default), so a crash of the web engine's graphics cannot bring
    /// Denice down.</summary>
    OwnProcess,
}
