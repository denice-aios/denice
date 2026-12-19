// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Denice.CrossPlatform.Windows.Native;

/// <summary>
/// The fields of a WAVEFORMATEX or WAVEFORMATEXTENSIBLE (mmreg.h) the browser audio needs, read from and written to its
/// little-endian bytes. Pure: no native call. The redirection hands a format a browser engine offers to the mixer side
/// as this record (the redirected render client's <c>Accepts</c> and <c>Initialize</c>, the wave-out target's <c>Open</c>).
/// </summary>
/// <param name="Tag">The format tag (1 PCM, 3 IEEE float, 0xFFFE extensible).</param>
/// <param name="Channels">The channel count.</param>
/// <param name="Rate">The sample rate.</param>
/// <param name="Bits">The bits per sample.</param>
/// <param name="Floating">Whether the samples are IEEE float, from the tag or the extensible sub-format.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct WaveFormat(int Tag, int Channels, int Rate, int Bits, bool Floating)
{
    /// <summary>The bytes of a WAVEFORMATEX with no extra data.</summary>
    internal const int BaseSize = 18;

    /// <summary>The bytes of a WAVEFORMATEXTENSIBLE.</summary>
    internal const int ExtensibleSize = 40;

    private const int PcmTag = 1;
    private const int FloatTag = 3;
    private const int ExtensibleTag = 0xFFFE;

    /// <summary>Gets a value indicating whether the mixer can take the samples without rate conversion.</summary>
    /// <param name="mixerRate">The mixer's sample rate.</param>
    /// <returns>Whether the format has the mixer's rate, one to eight channels, and 32-bit float or 16-bit integer samples.</returns>
    public bool IsMixable(int mixerRate) => Rate == mixerRate && Channels is >= 1 and <= 8 && ((Floating && Bits == 32) || (!Floating && Bits == 16));

    /// <summary>Describes the format for the redirection's call log.</summary>
    /// <returns>The tag, rate, channels, bits and sample kind.</returns>
    public string Describe() => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"format tag 0x{Tag:x}, {Rate} Hz, {Channels} ch, {Bits} bit, float={Floating}");

    /// <summary>Gets the bytes a format occupies, from its tag.</summary>
    /// <param name="tag">The format tag.</param>
    /// <returns>The size to read.</returns>
    internal static int SizeOf(int tag) => tag == ExtensibleTag ? ExtensibleSize : BaseSize;

    /// <summary>Reads a format.</summary>
    /// <param name="format">The WAVEFORMATEX bytes, at least <see cref="SizeOf"/> of its tag.</param>
    /// <returns>The fields.</returns>
    internal static WaveFormat Read(ReadOnlySpan<byte> format)
    {
        int tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
        bool floating = tag == FloatTag || (tag == ExtensibleTag && BinaryPrimitives.ReadUInt32LittleEndian(format[24..]) == FloatTag);
        return new WaveFormat(tag, BinaryPrimitives.ReadUInt16LittleEndian(format[2..]), (int)BinaryPrimitives.ReadUInt32LittleEndian(format[4..]), BinaryPrimitives.ReadUInt16LittleEndian(format[14..]), floating);
    }

    /// <summary>Writes a WAVEFORMATEXTENSIBLE with the KSDATAFORMAT_SUBTYPE_IEEE_FLOAT or _PCM sub-format.</summary>
    /// <param name="format">The <see cref="ExtensibleSize"/> bytes to write.</param>
    /// <param name="rate">The sample rate.</param>
    /// <param name="channels">The channel count (1 or 2).</param>
    /// <param name="bits">The bits per sample.</param>
    /// <param name="floating">Whether the samples are IEEE float.</param>
    internal static void WriteExtensible(Span<byte> format, int rate, int channels, int bits, bool floating)
    {
        format[..ExtensibleSize].Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(format, ExtensibleTag);
        BinaryPrimitives.WriteUInt16LittleEndian(format[2..], (ushort)channels);
        BinaryPrimitives.WriteUInt32LittleEndian(format[4..], (uint)rate);
        BinaryPrimitives.WriteUInt32LittleEndian(format[8..], (uint)(rate * channels * bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(format[12..], (ushort)(channels * bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(format[14..], (ushort)bits);
        BinaryPrimitives.WriteUInt16LittleEndian(format[16..], ExtensibleSize - BaseSize);
        BinaryPrimitives.WriteUInt16LittleEndian(format[18..], (ushort)bits);

        // dwChannelMask: SPEAKER_FRONT_CENTER for mono, SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT for stereo.
        BinaryPrimitives.WriteUInt32LittleEndian(format[20..], channels == 1 ? 4u : 3u);

        // SubFormat {0000000x-0000-0010-8000-00aa00389b71}: x is the WAVE_FORMAT tag.
        _ = new Guid(floating ? FloatTag : PcmTag, 0, 0x10, 0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71).TryWriteBytes(format[24..]);
    }
}
