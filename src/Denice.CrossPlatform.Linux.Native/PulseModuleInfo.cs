// Copyright (c) Denice.ai. All rights reserved.

using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Linux.Native;

/// <summary>One server module, as <c>pa_module_info</c> reports it.</summary>
/// <param name="Index">The module's index.</param>
/// <param name="Name">The module's name.</param>
/// <param name="Argument">The module's argument.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PulseModuleInfo(uint Index, string? Name, string? Argument);
