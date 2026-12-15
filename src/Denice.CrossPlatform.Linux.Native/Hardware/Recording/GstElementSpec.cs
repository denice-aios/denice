// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native.Hardware.Recording;

/// <summary>One element of a recording pipeline, created only from its expected packaged plugin.</summary>
/// <param name="Factory">The element factory.</param>
/// <param name="Plugin">The expected plugin basename in the packaged prefix.</param>
/// <param name="Name">The pipeline instance name.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct GstElementSpec(string Factory, string Plugin, string Name);
