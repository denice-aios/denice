// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native;
using Denice.Desktop.Audio;

namespace Denice.CrossPlatform.Linux.Browser;

/// <summary>
/// The JUMP_SLOT relocations of one loaded ELF image (found among the loaded images and read by <see cref="ElfImage"/>
/// through the loaded-image owner's view), and the patching of a slot even inside the image's read-only GNU_RELRO segment.
/// Only the named image's own imports change; every other image keeps its bindings.
/// </summary>
internal sealed class ElfJumpSlots
{
    private readonly IImagePatcher _patcher;
    private readonly Dictionary<string, nint> _slots;

    private ElfJumpSlots(IImagePatcher patcher, string path, nint baseAddress, Dictionary<string, nint> slots, ElfImage.Segments segments)
    {
        _patcher = patcher;
        Path = path;
        BaseAddress = baseAddress;
        _slots = slots;
        RelroStart = segments.RelroStart;
        RelroEnd = segments.RelroEnd;
    }

    /// <summary>Gets the image's path.</summary>
    internal string Path { get; }

    /// <summary>Gets the image's load bias.</summary>
    internal nint BaseAddress { get; }

    /// <summary>Gets the start of the image's GNU_RELRO segment, or zero.</summary>
    internal nint RelroStart { get; }

    /// <summary>Gets the end of the image's GNU_RELRO segment, or zero.</summary>
    internal nint RelroEnd { get; }

    /// <summary>Gets the number of JUMP_SLOT relocations.</summary>
    internal int Count => _slots.Count;

    /// <summary>Gets the imported names that have a JUMP_SLOT.</summary>
    internal IEnumerable<string> Names => _slots.Keys;

    /// <summary>Finds a loaded image by path suffix and reads its JUMP_SLOTs.</summary>
    /// <param name="patcher">The loaded-image owner.</param>
    /// <param name="suffix">The path suffix, such as "/libcef.so".</param>
    /// <returns>The image's slots.</returns>
    internal static ElfJumpSlots Find(IImagePatcher patcher, string suffix)
    {
        ArgumentNullException.ThrowIfNull(patcher);
        LoadedImage image = patcher.LoadedImages().FirstOrDefault(candidate => candidate.Name.EndsWith(suffix, StringComparison.Ordinal));
        if (image.Name is null)
        {
            throw new InvalidOperationException($"No loaded image ends with {suffix}.");
        }

        ElfImage.Segments segments = ElfImage.ReadSegments(patcher.View, image.Bias, image.Headers, image.HeaderCount);
        return new ElfJumpSlots(patcher, image.Name, image.Bias, ElfImage.ReadJumpSlots(patcher.View, image.Bias, segments.Dynamic), segments);
    }

    /// <summary>Gets one import's slot address.</summary>
    /// <param name="name">The imported symbol.</param>
    /// <returns>The slot, or zero when the image has no JUMP_SLOT for it.</returns>
    internal nint Slot(string name) => _slots.GetValueOrDefault(name);

    /// <summary>Replaces one import's bound target and returns the original target.</summary>
    /// <param name="name">The imported symbol.</param>
    /// <param name="replacement">The new target.</param>
    /// <returns>The target the slot held, which the replacement forwards to.</returns>
    internal nint Patch(string name, nint replacement)
    {
        nint slot = Slot(name);
        if (slot == 0)
        {
            throw new InvalidOperationException($"{Path} has no JUMP_SLOT for {name}.");
        }

        bool relro = slot >= RelroStart && slot < RelroEnd;
        nint original = _patcher.ReplaceSlot(slot, replacement, relro);
        AudioTrace.Note($"patched {name} slot 0x{slot:x} (image offset 0x{slot - BaseAddress:x}, in GNU_RELRO={relro}, bound before patch={original != 0}) from 0x{original:x}");
        return original;
    }
}
