// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.Engine.Messages;

/// <summary>A body with nothing in it, <c>{}</c>: a request that needs no input, or a reply whose only answer is that it is done.</summary>
public sealed record Empty
{
    /// <summary>Gets the one value.</summary>
    public static Empty Value { get; } = new();
}
