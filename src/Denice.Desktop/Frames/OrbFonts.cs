// Copyright (c) Denice.ai. All rights reserved.

using Denice.Abstractions.Contracts;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// The built-in fonts a text is written in (<see cref="OrbFont"/>), embedded in this assembly with their SIL Open Font
/// Licences (Fonts/*-OFL.txt), Tim, Dec 15: "ship the four built-in fonts (Noto Sans, OpenDyslexic, Atkinson Hyperlegible
/// Next, Lexend)". Noto Sans, Atkinson Hyperlegible Next and Lexend are their variable fonts from google/fonts
/// (<c>ofl/</c>), read at their default instance; OpenDyslexic is its Regular and Bold from antijingoist/opendyslexic
/// (<c>compiled/</c>). No italics. A text's weight (<see cref="OrbWeight"/>) is a variable font's weight axis at 400 or
/// 700, and OpenDyslexic's Regular or Bold file. Each face is read once and shared.
/// </summary>
internal static class OrbFonts
{
    // The variable fonts' weight axis, its four-byte tag.
    private const uint WeightAxis = ('w' << 24) | ('g' << 16) | ('h' << 8) | 't';

    private static readonly OrbWeight[] Weights = Enum.GetValues<OrbWeight>();
    private static readonly Lazy<SKTypeface>[] Faces =
        [.. Enum.GetValues<OrbFont>().SelectMany(font => Weights.Select(weight => new Lazy<SKTypeface>(() => Load(font, weight))))];

    /// <summary>Gets a font's name as people know it, such as <c>Noto Sans</c>.</summary>
    /// <param name="font">The font.</param>
    /// <returns>The name.</returns>
    internal static string Name(OrbFont font) => font switch
    {
        OrbFont.NotoSans => "Noto Sans",
        OrbFont.OpenDyslexic => "OpenDyslexic",
        OrbFont.AtkinsonHyperlegibleNext => "Atkinson Hyperlegible Next",
        OrbFont.Lexend => "Lexend",
        _ => throw new ArgumentOutOfRangeException(nameof(font), font, "No such built-in font."),
    };

    /// <summary>Gets a font's typeface at a weight, read from its embedded file the first time.</summary>
    /// <param name="font">The font.</param>
    /// <param name="weight">The weight.</param>
    /// <returns>The typeface, shared.</returns>
    internal static SKTypeface Face(OrbFont font, OrbWeight weight) => Faces[((int)font * Weights.Length) + (int)weight].Value;

    /// <summary>Gets the embedded file a font is written from at a weight.</summary>
    /// <param name="font">The font.</param>
    /// <param name="weight">The weight: only OpenDyslexic has a file of its own for it.</param>
    /// <returns>The file's name under Fonts/.</returns>
    internal static string File(OrbFont font, OrbWeight weight) => font switch
    {
        OrbFont.NotoSans => "NotoSans.ttf",
        OrbFont.OpenDyslexic => weight == OrbWeight.Bold ? "OpenDyslexic-Bold.otf" : "OpenDyslexic-Regular.otf",
        OrbFont.AtkinsonHyperlegibleNext => "AtkinsonHyperlegibleNext.ttf",
        OrbFont.Lexend => "Lexend.ttf",
        _ => throw new ArgumentOutOfRangeException(nameof(font), font, "No such built-in font."),
    };

    /// <summary>A font at a weight: its own file, or the variable font's file set to the weight on its weight axis.</summary>
    private static SKTypeface Load(OrbFont font, OrbWeight weight)
    {
        string file = File(font, weight);
        if (font == OrbFont.OpenDyslexic || weight == OrbWeight.Regular)
        {
            return Read(file);
        }

        using SKTypeface regular = Read(file);
        SKFontVariationPositionCoordinate[] bold = [new() { Axis = WeightAxis, Value = 700 }];
        return regular.Clone(bold) ?? throw new InvalidOperationException($"Denice's embedded font {file} has no weight axis.");
    }

    private static SKTypeface Read(string file)
    {
        string resource = "Denice.Desktop.Fonts." + file;
        using Stream stream = typeof(OrbFonts).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Denice is missing its embedded font {resource}.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        using SKData data = SKData.CreateCopy(bytes.ToArray());
        return SKTypeface.FromData(data) ?? throw new InvalidOperationException($"Denice's embedded font {resource} does not read.");
    }
}
