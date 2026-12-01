// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Text;

namespace Denice.CrossPlatform.Windows;

/// <summary>
/// Reads the system product name from a raw SMBIOS table as <c>GetSystemFirmwareTable('RSMB')</c> returns it: an 8-byte
/// header (calling method, major and minor version, DMI revision, then the table length), then the structures. Each
/// structure has a type, a formatted-area length and a handle, its formatted area, then its strings, each NUL-terminated,
/// the set ended by an extra NUL. The System Information structure (type 1) holds the product name's string number at
/// offset 5 (DMTF DSP0134).
/// </summary>
internal static class SmbiosTable
{
    private const int HeaderLength = 8;
    private const byte SystemInformation = 1;
    private const byte EndOfTable = 127;
    private const int ProductNameOffset = 5;
    private static readonly byte[] StringSetEnd = [0, 0];

    /// <summary>Reads the system product name.</summary>
    /// <param name="raw">The raw SMBIOS table with its 8-byte header.</param>
    /// <returns>The product name, or <see langword="null"/> when the table has none.</returns>
    internal static string? ReadSystemProductName(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < HeaderLength)
        {
            return null;
        }

        int length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(raw[4..]), (uint)(raw.Length - HeaderLength));
        ReadOnlySpan<byte> table = raw.Slice(HeaderLength, length);
        int position = 0;
        while (position + 4 <= table.Length)
        {
            byte type = table[position];
            int formatted = table[position + 1];
            if (formatted < 4 || position + formatted > table.Length)
            {
                return null;
            }

            int strings = position + formatted;
            if (type == SystemInformation)
            {
                return formatted > ProductNameOffset ? ReadString(table[strings..], table[position + ProductNameOffset]) : null;
            }

            if (type == EndOfTable)
            {
                return null;
            }

            int found = table[strings..].IndexOf(StringSetEnd);
            position = found < 0 ? table.Length : strings + found + StringSetEnd.Length;
        }

        return null;
    }

    // String number n (1-based) of a structure's string set; zero means the structure has no such string.
    private static string? ReadString(ReadOnlySpan<byte> strings, byte number)
    {
        if (number == 0)
        {
            return null;
        }

        int index = 1;
        while (strings.Length > 0 && strings[0] != 0)
        {
            int terminator = strings.IndexOf((byte)0);
            if (terminator < 0)
            {
                return null;
            }

            if (index == number)
            {
                string text = Encoding.ASCII.GetString(strings[..terminator]).Trim();
                return text.Length == 0 ? null : text;
            }

            strings = strings[(terminator + 1)..];
            index++;
        }

        return null;
    }
}
