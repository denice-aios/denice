// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;

namespace Denice.Tests;

/// <summary>A test crash's watch: its number among the crashes, and how many times it was disposed.</summary>
/// <param name="number">Its number, counted from 1.</param>
internal sealed class TestRecoveryWatch(int number) : RecoveryWatch
{
    /// <summary>Gets its number among the crashes, counted from 1.</summary>
    internal int Number => number;

    /// <summary>Gets how many times it was disposed.</summary>
    internal int Disposals { get; private set; }

    /// <inheritdoc />
    protected override void Dispose(bool disposing) => Disposals++;
}
