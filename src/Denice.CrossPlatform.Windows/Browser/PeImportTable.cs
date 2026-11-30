// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Denice.CrossPlatform.Windows.Browser;

/// <summary>
/// The ordinary and delay-load import slots of a loaded PE32+ image (x64 and arm64), read from its import and
/// delay-import directories as image-relative addresses. Pure: it reads the mapped image's bytes and makes no native call.
/// </summary>
internal sealed class PeImportTable
{
    /// <summary>The key prefix of a delay-load import.</summary>
    internal const string DelayPrefix = "delay:";

    private const int Pe32PlusMagic = 0x20B;
    private const int ImportDescriptorSize = 20;
    private const int DelayDescriptorSize = 32;
    private readonly Dictionary<string, long> _slots;

    private PeImportTable(uint imageSize, Dictionary<string, long> slots)
    {
        ImageSize = imageSize;
        _slots = slots;
    }

    /// <summary>Gets the image size (SizeOfImage).</summary>
    internal uint ImageSize { get; }

    /// <summary>Gets every import key ("dll!name" or "dll!#ordinal", any case, "delay:" prefix for delay imports).</summary>
    internal IEnumerable<string> Keys => _slots.Keys;

    /// <summary>Reads the import slots of a mapped image.</summary>
    /// <param name="image">The mapped image, from its base, at least its headers and every import table it names.</param>
    /// <returns>The slots.</returns>
    /// <exception cref="InvalidOperationException">The image is not a PE32+ image.</exception>
    internal static PeImportTable Read(ReadOnlySpan<byte> image)
    {
        if (image.Length < 0x40 || BinaryPrimitives.ReadUInt16LittleEndian(image) != 0x5A4D)
        {
            throw new InvalidOperationException("The module is not a PE image.");
        }

        int headers = BinaryPrimitives.ReadInt32LittleEndian(image[0x3C..]);
        if (BinaryPrimitives.ReadUInt32LittleEndian(image[headers..]) != 0x4550 || BinaryPrimitives.ReadUInt16LittleEndian(image[(headers + 24)..]) != Pe32PlusMagic)
        {
            throw new InvalidOperationException("The module is not a PE32+ image.");
        }

        uint size = BinaryPrimitives.ReadUInt32LittleEndian(image[(headers + 24 + 56)..]);

        // PE32+ optional header: data directories start at 112; import is entry 1, delay import is entry 13.
        int directories = headers + 24 + 112;
        var slots = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        ReadImports(image, BinaryPrimitives.ReadUInt32LittleEndian(image[(directories + 8)..]), slots);
        ReadDelayImports(image, BinaryPrimitives.ReadUInt32LittleEndian(image[(directories + (13 * 8))..]), slots);
        return new PeImportTable(size, slots);
    }

    /// <summary>Reads a zero-terminated UTF-8 name at an offset in a mapped image.</summary>
    /// <param name="image">The mapped image.</param>
    /// <param name="offset">The name's offset (RVA).</param>
    /// <returns>The name.</returns>
    internal static string Text(ReadOnlySpan<byte> image, uint offset)
    {
        ReadOnlySpan<byte> text = image[(int)offset..];
        int end = text.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? text : text[..end]);
    }

    /// <summary>Gets a slot's image-relative address.</summary>
    /// <param name="key">The import key.</param>
    /// <returns>The slot's offset from the image base, or -1 when the image has no such import.</returns>
    internal long Slot(string key) => _slots.TryGetValue(key, out long slot) ? slot : -1;

    /// <summary>Gets a value indicating whether an address points into the image (an unresolved delay-load thunk).</summary>
    /// <param name="imageBase">The image base.</param>
    /// <param name="address">The address a slot holds.</param>
    /// <returns>Whether it lies inside the image.</returns>
    internal bool IsInside(nint imageBase, nint address) => address >= imageBase && address < imageBase + (nint)ImageSize;

    private static void ReadImports(ReadOnlySpan<byte> image, uint directory, Dictionary<string, long> slots)
    {
        for (int descriptor = (int)directory; directory != 0 && BinaryPrimitives.ReadUInt32LittleEndian(image[(descriptor + 12)..]) != 0; descriptor += ImportDescriptorSize)
        {
            string dll = Text(image, BinaryPrimitives.ReadUInt32LittleEndian(image[(descriptor + 12)..]));
            uint names = BinaryPrimitives.ReadUInt32LittleEndian(image[descriptor..]);
            uint addresses = BinaryPrimitives.ReadUInt32LittleEndian(image[(descriptor + 16)..]);
            ReadThunks(image, dll, names != 0 ? names : addresses, addresses, string.Empty, slots);
        }
    }

    private static void ReadDelayImports(ReadOnlySpan<byte> image, uint directory, Dictionary<string, long> slots)
    {
        for (int descriptor = (int)directory; directory != 0 && BinaryPrimitives.ReadUInt32LittleEndian(image[(descriptor + 4)..]) != 0; descriptor += DelayDescriptorSize)
        {
            string dll = Text(image, BinaryPrimitives.ReadUInt32LittleEndian(image[(descriptor + 4)..]));
            ReadThunks(image, dll, BinaryPrimitives.ReadUInt32LittleEndian(image[(descriptor + 16)..]), BinaryPrimitives.ReadUInt32LittleEndian(image[(descriptor + 12)..]), DelayPrefix, slots);
        }
    }

    private static void ReadThunks(ReadOnlySpan<byte> image, string dll, uint names, uint addresses, string prefix, Dictionary<string, long> slots)
    {
        int index = 0;
        for (ulong thunk = BinaryPrimitives.ReadUInt64LittleEndian(image[(int)names..]); thunk != 0; thunk = BinaryPrimitives.ReadUInt64LittleEndian(image[(int)(names + (++index * 8))..]))
        {
            string name = (thunk & (1UL << 63)) != 0
                ? "#" + (thunk & 0xFFFF).ToString(CultureInfo.InvariantCulture)
                : Text(image, (uint)thunk + 2);
            slots[prefix + dll + "!" + name] = addresses + (index * 8L);
        }
    }
}
