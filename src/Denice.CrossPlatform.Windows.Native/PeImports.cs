// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using Denice.Composition;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The import slots of one loaded module (libcef.dll), from its <see cref="PeImportTable"/>, and the patching of one
/// slot. A delay-load slot still holding an address inside the image is the unresolved delay-load thunk; replacing it
/// means the delay-load helper never runs for that import. The mapped image and the slot write are
/// <see cref="IImagePatcher"/>'s; each patch is noted in the redirection's trace.
/// </summary>
internal sealed class PeImports
{
    private readonly PeImportTable _table;
    private readonly ICefAudioSink _trace;

    private PeImports(nint module, PeImportTable table, ICefAudioSink trace)
    {
        Module = module;
        _table = table;
        _trace = trace;
    }

    /// <summary>Gets the module base.</summary>
    internal nint Module { get; }

    /// <summary>Gets the image size.</summary>
    internal uint Size => _table.ImageSize;

    /// <summary>Gets every import key ("dll!name" or "dll!#ordinal", any case, "delay:" prefix for delay imports).</summary>
    internal IEnumerable<string> Keys => _table.Keys;

    /// <summary>Reads a loaded module's import slots.</summary>
    /// <param name="moduleName">The module, such as "libcef.dll".</param>
    /// <param name="trace">The redirection's sink, whose trace notes each patch.</param>
    /// <returns>The slots.</returns>
    internal static PeImports Find(string moduleName, ICefAudioSink trace)
    {
        ArgumentNullException.ThrowIfNull(trace);
        IImagePatcher patcher = ServiceLookup.Get<IImagePatcher>();
        nint module = patcher.FindModule(moduleName);
        if (module == 0)
        {
            throw new InvalidOperationException(moduleName + " is not loaded.");
        }

        return new PeImports(module, PeImportTable.Read(patcher.MappedImage(module)), trace);
    }

    /// <summary>Gets a slot.</summary>
    /// <param name="key">The import key.</param>
    /// <returns>The slot address, or zero.</returns>
    internal nint Slot(string key)
    {
        long offset = _table.Slot(key);
        return offset < 0 ? 0 : Module + (nint)offset;
    }

    /// <summary>Replaces a slot's target and returns what it held.</summary>
    /// <param name="key">The import key.</param>
    /// <param name="replacement">The new target.</param>
    /// <returns>The previous target.</returns>
    internal nint Patch(string key, nint replacement)
    {
        nint slot = Slot(key);
        if (slot == 0)
        {
            throw new InvalidOperationException("libcef.dll has no import slot " + key + ".");
        }

        if (!ServiceLookup.Get<IImagePatcher>().TryReplaceSlot(slot, replacement, out nint original))
        {
            throw new InvalidOperationException("VirtualProtect failed for " + key + ".");
        }

        if (_trace.IsTracing)
        {
            _trace.Note(string.Create(CultureInfo.InvariantCulture, $"patched {key} slot 0x{slot:x} (was 0x{original:x}, unresolved delay-load thunk={_table.IsInside(Module, original)})"));
        }

        return original;
    }

    /// <summary>Replaces a slot's target when the module imports it; an absent import is noted and left alone.</summary>
    /// <param name="key">The import key.</param>
    /// <param name="replacement">The new target.</param>
    internal void PatchIfPresent(string key, nint replacement)
    {
        if (Slot(key) == 0)
        {
            if (_trace.IsTracing)
            {
                _trace.Note("absent import " + key);
            }

            return;
        }

        _ = Patch(key, replacement);
    }
}
