// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Abstractions.Contracts;

/// <summary>Starts DENICE's own bundled helper programs, and nothing else, with piped standard input and output.</summary>
public interface IPlatformHelperProcesses
{
    /// <summary>Starts a bundled helper by name (for example "denice-speech") from DENICE's installation.</summary>
    /// <param name="helper">The helper's name; any name that is not a bundled helper is refused.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>The running helper.</returns>
    IHelperProcess Start(string helper, IReadOnlyList<string> arguments);
}
