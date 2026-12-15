// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Desktop.Frames;

/// <summary>The loop-iteration scope of a window whose OS needs none (Windows, Linux): disposing it does nothing.</summary>
public sealed class NoIterationScope : IDisposable
{
    private NoIterationScope()
    {
    }

    /// <summary>Gets the shared scope.</summary>
    public static IDisposable Instance { get; } = new NoIterationScope();

    /// <inheritdoc />
    public void Dispose()
    {
        // Nothing was opened.
    }
}
