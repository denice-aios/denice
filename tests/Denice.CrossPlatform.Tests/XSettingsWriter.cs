// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Text;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// Writes an XSETTINGS property (<c>_XSETTINGS_SETTINGS</c>) as a desktop's settings manager does, in either byte order.
/// </summary>
/// <param name="bigEndian">Whether the manager writes most significant byte first.</param>
internal sealed class XSettingsWriter(bool bigEndian)
{
    private readonly List<byte> _bytes = [];
    private uint _count;

    internal XSettingsWriter Integer(string name, int value)
    {
        Head(0, name);
        Card32((uint)value);
        return this;
    }

    internal XSettingsWriter Text(string name, string value)
    {
        Head(1, name);
        Card32((uint)value.Length);
        Padded(Encoding.ASCII.GetBytes(value));
        return this;
    }

    internal XSettingsWriter Colour(string name)
    {
        Head(2, name);
        _bytes.AddRange(new byte[8]);
        return this;
    }

    internal byte[] Done()
    {
        var header = new byte[12];
        header[0] = bigEndian ? (byte)1 : (byte)0;
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), 7);
            BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(8), _count);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 7);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), _count);
        }

        return [.. header, .. _bytes];
    }

    private void Head(byte type, string name)
    {
        _count++;
        byte[] length = new byte[2];
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)name.Length);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)name.Length);
        }

        _bytes.AddRange([type, 0, length[0], length[1]]);
        Padded(Encoding.ASCII.GetBytes(name));
        Card32(_count);
    }

    private void Card32(uint value)
    {
        byte[] bytes = new byte[4];
        if (bigEndian)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        }

        _bytes.AddRange(bytes);
    }

    private void Padded(byte[] bytes)
    {
        _bytes.AddRange(bytes);
        _bytes.AddRange(new byte[(4 - (bytes.Length % 4)) % 4]);
    }
}
