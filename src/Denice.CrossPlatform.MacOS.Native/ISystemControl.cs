// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.MacOS.Native;

/// <summary>
/// The kernel's system values read by name with <c>sysctlbyname(3)</c>: the one owner of libc's <c>sysctlbyname</c> in the
/// native owner table. The macOS system information (the machine model, the OS version and the processor) reads every value
/// through it.
/// </summary>
public interface ISystemControl
{
    /// <summary>Reads a 32-bit integer value.</summary>
    /// <param name="name">The sysctl name (for example <c>hw.physicalcpu</c>).</param>
    /// <returns>The value, or <see langword="null"/> when the name is absent (such as <c>hw.optional.arm64</c> on an Intel
    /// Mac) or its value is not 32 bits.</returns>
    int? ReadInt32(string name);

    /// <summary>Reads a string value.</summary>
    /// <param name="name">The sysctl name (for example <c>hw.model</c>).</param>
    /// <returns>The value without its terminating NUL, or <see langword="null"/> when the name is absent or its value
    /// empty.</returns>
    string? ReadString(string name);
}
