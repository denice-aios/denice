// Copyright (c) Denice.ai. All rights reserved.

namespace Denice.CrossPlatform.Windows.Native.Hardware.Recording;

/// <summary>
/// How many video samples Media Foundation still holds on each of the recorder's NV12 slots: a write counts one on its
/// slot, and the slot's tracked-sample allocator callback (<see cref="SampleRelease"/>) counts it off when the sink writer
/// releases the sample, on a Media Foundation thread. The writer owns it (<see cref="ISinkWriter.SampleSlots"/>); the
/// recorder only reads it, to know which slot's texture is free again.
/// </summary>
public sealed class VideoSampleSlots
{
    private readonly int[] _held;

    /// <summary>Initializes a new instance of the <see cref="VideoSampleSlots"/> class, every slot free.</summary>
    /// <param name="capacity">The number of slots.</param>
    internal VideoSampleSlots(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _held = new int[capacity];
    }

    /// <summary>Gets the samples Media Foundation holds on every slot together.</summary>
    public int Total
    {
        get
        {
            int total = 0;
            for (int slot = 0; slot < _held.Length; slot++)
            {
                total += Held(slot);
            }

            return total;
        }
    }

    /// <summary>Gets the number of slots.</summary>
    internal int Capacity => _held.Length;

    /// <summary>Gets the samples Media Foundation holds on one slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The samples not yet released.</returns>
    public int Held(int slot) => Volatile.Read(ref _held[slot]);

    /// <summary>Counts a sample written on a slot.</summary>
    /// <param name="slot">The slot.</param>
    internal void Written(int slot) => Interlocked.Increment(ref _held[slot]);

    /// <summary>Counts off a sample Media Foundation released from a slot.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns><see langword="false"/>, with nothing counted off, when the slot holds no sample.</returns>
    internal bool Released(int slot)
    {
        if (Interlocked.Decrement(ref _held[slot]) >= 0)
        {
            return true;
        }

        _ = Interlocked.Increment(ref _held[slot]);
        return false;
    }
}
