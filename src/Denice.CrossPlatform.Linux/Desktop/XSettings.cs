// Copyright (c) Denice.ai. All rights reserved.

using System.Buffers.Binary;
using System.Text;

namespace Denice.CrossPlatform.Linux.Desktop;

/// <summary>
/// The XSETTINGS manager's <c>_XSETTINGS_SETTINGS</c> property (the freedesktop.org XSETTINGS specification), read for
/// <c>Gtk/EnableAnimations</c>, the desktop's "enable animations" setting that GNOME, Xfce, MATE, Cinnamon and KDE's GTK
/// settings bridge publish: 0 is Reduce Motion on. The layout: a byte order byte (0 least significant byte first, 1 most),
/// three unused bytes, a serial and a setting count (CARD32 each); then each setting: its type (0 integer, 1 string,
/// 2 colour), an unused byte, its name's length (CARD16), the name padded to 4 bytes, its last-change serial (CARD32), and
/// its value: an INT32; a CARD32 length and the text padded to 4 bytes; or four CARD16 colour channels. Pure: no native
/// call.
/// </summary>
internal static class XSettings
{
    /// <summary>The setting that turns the desktop's animations on (1) or off (0).</summary>
    internal const string EnableAnimations = "Gtk/EnableAnimations";

    private const int HeaderBytes = 12;
    private const byte IntegerType = 0;
    private const byte StringType = 1;
    private const byte ColourType = 2;
    private const int ColourBytes = 8;

    /// <summary>Reads an integer setting from the property's bytes.</summary>
    /// <param name="settings">The <c>_XSETTINGS_SETTINGS</c> property.</param>
    /// <param name="name">The setting's name.</param>
    /// <returns>The setting's value, or <see langword="null"/> when the property has no integer setting of that name or is malformed.</returns>
    internal static int? ReadInteger(ReadOnlySpan<byte> settings, string name)
    {
        if (settings.Length < HeaderBytes || settings[0] > 1)
        {
            return null;
        }

        bool bigEndian = settings[0] == 1;
        uint count = Card32(settings[8..], bigEndian);
        int at = HeaderBytes;
        for (uint index = 0; index < count; index++)
        {
            if (!Fits(settings, at, 4))
            {
                return null;
            }

            byte type = settings[at];
            int nameLength = bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(settings[(at + 2)..]) : BinaryPrimitives.ReadUInt16LittleEndian(settings[(at + 2)..]);
            at += 4;
            if (!Fits(settings, at, Padded(nameLength) + 4))
            {
                return null;
            }

            bool named = string.Equals(Encoding.ASCII.GetString(settings.Slice(at, nameLength)), name, StringComparison.Ordinal);
            at += Padded(nameLength) + 4;
            switch (type)
            {
                case IntegerType when Fits(settings, at, 4):
                    if (named)
                    {
                        return (int)Card32(settings[at..], bigEndian);
                    }

                    at += 4;
                    break;
                case StringType when Fits(settings, at, 4):
                    uint textLength = Card32(settings[at..], bigEndian);
                    if (textLength > int.MaxValue - 8)
                    {
                        return null;
                    }

                    at += 4 + Padded((int)textLength);
                    break;
                case ColourType:
                    at += ColourBytes;
                    break;
                default:
                    return null;
            }
        }

        return null;
    }

    private static uint Card32(ReadOnlySpan<byte> bytes, bool bigEndian) =>
        bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);

    private static int Padded(int length) => (length + 3) & ~3;

    private static bool Fits(ReadOnlySpan<byte> bytes, int at, int length) => at >= 0 && length >= 0 && at <= bytes.Length - length;
}
