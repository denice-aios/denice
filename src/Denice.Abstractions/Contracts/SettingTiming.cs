// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>When code intends to read a setting: at every use, or only while Denice starts.</summary>
public enum SettingTiming
{
    /// <summary>Read at every use; the next read sees a change.</summary>
    Immediate,

    /// <summary>
    /// Read at startup; a provider keeps the assignment it loaded privately and reports whether its current assignment
    /// differs from it.
    /// </summary>
    AtStartup,
}
