// Copyright (c) Denice.ai. All rights reserved.

using Denice.CrossPlatform.Linux.Native;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The image patcher a redirection test wraps around the real one (<c>t.Wrap&lt;IImagePatcher&gt;</c>): it reads this test
/// process's loaded images through the real patcher, so a redirection installs against a real image, but it never writes
/// a slot or installs a dlsym hook. It records what the redirection asked for instead.
/// </summary>
internal sealed class ImagePatcherProbe : IImagePatcher
{
    private readonly IImagePatcher _real;

    /// <summary>Initializes a new instance of the <see cref="ImagePatcherProbe"/> class.</summary>
    /// <param name="real">The real patcher the layer below answers.</param>
    internal ImagePatcherProbe(IImagePatcher real) => _real = real;

    /// <summary>Gets the slots a redirection asked to replace; none is replaced.</summary>
    internal List<nint> ReplacedSlots { get; } = [];

    /// <summary>Gets the target a redirection asked to hand libcef.so's dlsym lookups to, or null.</summary>
    internal ISymbolLookupTarget? LookupTarget { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<LoadedImage> LoadedImages() => _real.LoadedImages();

    /// <inheritdoc />
    public ReadOnlySpan<byte> View(nint address, int length) => _real.View(address, length);

    /// <inheritdoc />
    public nint ReplaceSlot(nint slot, nint replacement, bool relro)
    {
        ReplacedSlots.Add(slot);
        return 0;
    }

    /// <inheritdoc />
    public void RedirectSymbolLookups(ISymbolLookupTarget target, Func<nint, nint> patch) => LookupTarget = target;
}
