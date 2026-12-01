// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Globalization;
using Denice.CrossPlatform.Windows.Browser;

namespace Denice.CrossPlatform.Windows.Proof;

/// <summary>Names an exported function of a loaded module from its mapped image's export directory (PE32+).</summary>
internal static class PeExports
{
    /// <summary>Finds every export name that resolves to <paramref name="function"/>.</summary>
    /// <param name="image">The module's mapped image.</param>
    /// <param name="module">The module base.</param>
    /// <param name="function">The function address.</param>
    /// <returns>The names, comma separated, or a description of the unnamed function's RVA.</returns>
    internal static string NameAt(ReadOnlySpan<byte> image, nint module, nint function)
    {
        // PE32+ optional header: data directories start at 112; the export directory is entry 0.
        int headers = BinaryPrimitives.ReadInt32LittleEndian(image[0x3C..]);
        int exports = (int)BinaryPrimitives.ReadUInt32LittleEndian(image[(headers + 24 + 112)..]);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(image[(exports + 24)..]);
        int functions = (int)BinaryPrimitives.ReadUInt32LittleEndian(image[(exports + 28)..]);
        int names = (int)BinaryPrimitives.ReadUInt32LittleEndian(image[(exports + 32)..]);
        int ordinals = (int)BinaryPrimitives.ReadUInt32LittleEndian(image[(exports + 36)..]);
        long rva = function - module;
        var found = new List<string>();
        for (int index = 0; index < count; index++)
        {
            int ordinal = BinaryPrimitives.ReadUInt16LittleEndian(image[(ordinals + (2 * index))..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(image[(functions + (4 * ordinal))..]) == rva)
            {
                found.Add(PeImportTable.Text(image, BinaryPrimitives.ReadUInt32LittleEndian(image[(names + (4 * index))..])));
            }
        }

        return found.Count > 0 ? string.Join(", ", found) : string.Create(CultureInfo.InvariantCulture, $"(unnamed, rva 0x{rva:x})");
    }
}
