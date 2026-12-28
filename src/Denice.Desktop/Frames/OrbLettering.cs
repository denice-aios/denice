// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Text;
using Denice.Abstractions.Contracts;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// A text as the orb writes it (<see cref="OrbText"/>): each letter its glyph's outline in one of the built-in fonts
/// (<see cref="OrbFonts"/>), with no shaping library, so each letter is its own glyph set one after another, one line under
/// another, each line centred, the whole text fitted across the figure (<see cref="OrbFigure"/>). Each letter is a shape
/// (<see cref="ShapeObject"/>) given a little depth with <see cref="ShapeDepth.Extrude"/> at <see cref="Depth"/>, the depth
/// of the coin's symbols, so its points can spread over its front, back and sides. Text that needs shaping (Arabic, Hebrew,
/// Indic, Thai) and emoji are refused with the character named, as is a character the font has no letter for.
/// </summary>
internal static class OrbLettering
{
    /// <summary>The most letters a text has, its lines' breaks not counted.</summary>
    internal const int MostLetters = 32;

    /// <summary>The most lines a text has.</summary>
    internal const int MostLines = 3;

    /// <summary>Each letter's depth, in the figure's units: the coin's symbols' (aaie-coin.json's relief).</summary>
    internal const float Depth = 0.035f;

    // The size the glyphs are read at, in the font's points; the text is fitted to the figure afterwards.
    private const float ReadSize = 100;

    /// <summary>Writes a text as its letters' shapes, in the figure's units: -1..1 across its longer side, y up, centred.</summary>
    /// <param name="text">The text, its lines broken by <c>\n</c>.</param>
    /// <param name="font">The built-in font.</param>
    /// <param name="weight">The weight.</param>
    /// <param name="light">The letters' light in the orb.</param>
    /// <returns>Each letter's shape.</returns>
    /// <exception cref="ArgumentException">The text cannot be written: why, with the character named.</exception>
    internal static IReadOnlyList<ShapeObject> Shapes(string text, OrbFont font, OrbWeight weight, SKColor light)
    {
        ArgumentNullException.ThrowIfNull(text);
        using var reading = new SKFont(OrbFonts.Face(font, weight), ReadSize);
        Check(text, font, reading);
        var letters = new List<(Rune Letter, SKPath Outline)>();
        var shapes = new List<ShapeObject>();
        try
        {
            Written(text, reading, letters);
            Fitted(letters, light, shapes);
            return shapes;
        }
        finally
        {
            // The outlines are this method's own: each letter's base is traced from its outline and keeps its own curves.
            foreach ((_, SKPath outline) in letters)
            {
                outline.Dispose();
            }
        }
    }

    /// <summary>
    /// Fits the letters across the figure, its longer side -1..1, y up, each a shape given its depth, adding each shape to
    /// the list as it is made. Should one fail, every shape in the list is disposed before the failure goes on, so none
    /// made before it is left undisposed.
    /// </summary>
    /// <param name="letters">Each letter and its outline, centred; the outlines are transformed into the figure's units.</param>
    /// <param name="light">The letters' light in the orb.</param>
    /// <param name="shapes">Where each letter's shape is added, which its caller owns once this returns.</param>
    internal static void Fitted(List<(Rune Letter, SKPath Outline)> letters, SKColor light, List<ShapeObject> shapes)
    {
        ArgumentNullException.ThrowIfNull(letters);
        ArgumentNullException.ThrowIfNull(shapes);
        SKRect all = letters.Select(letter => letter.Outline.Bounds).Aggregate(SKRect.Union);
        float scale = 2 / Math.Max(all.Width, all.Height);
        SKMatrix fit = SKMatrix.CreateTranslation(-all.MidX, -all.MidY).PostConcat(SKMatrix.CreateScale(scale, -scale));
        var material = new ShapeMaterial(ShapeMaterialKind.Solid, light, 1);
        try
        {
            foreach ((Rune letter, SKPath outline) in letters)
            {
                outline.Transform(fit);
                shapes.Add(new ShapeObject(letter.ToString(), ShapeBase.Symbol(outline), ShapeDepth.Extrude(Depth), material, ShapePlacement.Centred(1), ShapeFacing.Space, ShapeMoves.None));
            }
        }
        catch
        {
            foreach (ShapeObject shape in shapes)
            {
                shape.Dispose();
            }

            throw;
        }
    }

    /// <summary>Reads each letter's outline into the list, which its caller releases, each line centred.</summary>
    private static void Written(string text, SKFont reading, List<(Rune Letter, SKPath Outline)> letters)
    {
        string[] lines = text.Split('\n');
        for (int line = 0; line < lines.Length; line++)
        {
            Rune[] runes = [.. lines[line].EnumerateRunes()];
            ushort[] glyphs = [.. runes.Select(rune => reading.GetGlyph(rune.Value))];
            SKPoint[] at = reading.GetGlyphPositions(glyphs, new SKPoint(0, line * reading.Spacing));
            int first = letters.Count;
            for (int glyph = 0; glyph < glyphs.Length; glyph++)
            {
                using SKPath? outline = reading.GetGlyphPath(glyphs[glyph]);
                if (outline is null || outline.IsEmpty)
                {
                    continue;
                }

                outline.Transform(SKMatrix.CreateTranslation(at[glyph].X, at[glyph].Y));

                // A variable font's glyph may cross itself; simplified, its holes read the same by the even-odd rule.
                letters.Add((runes[glyph], outline.Simplify() ?? new SKPath(outline)));
            }

            Centre(letters, first);
        }
    }

    /// <summary>Checks that the text can be written in the font, refusing it with the reason otherwise.</summary>
    private static void Check(string text, OrbFont font, SKFont reading)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("The text has nothing to write.", nameof(text));
        }

        int lines = text.Count(character => character == '\n') + 1;
        int letters = text.EnumerateRunes().Count(rune => rune.Value != '\n');
        if (lines > MostLines || letters > MostLetters)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"The text has {letters} letters on {lines} lines; the orb writes at most {MostLetters} letters on {MostLines} lines."),
                nameof(text));
        }

        foreach (Rune rune in text.EnumerateRunes().Where(rune => rune.Value != '\n'))
        {
            if (Refusal(rune, font, reading) is { } refusal)
            {
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"The orb cannot write '{rune}' (U+{rune.Value:X4}): {refusal}."), nameof(text));
            }
        }
    }

    /// <summary>Why a character cannot be written, or <see langword="null"/> when it can.</summary>
    private static string? Refusal(Rune rune, OrbFont font, SKFont reading)
    {
        if (Shaped(rune) is { } script)
        {
            return $"{script} needs shaping, which the orb does not do";
        }

        if (Emoji(rune))
        {
            return "emoji are not drawn in the orb";
        }

        if (Rune.IsControl(rune))
        {
            return "it is not a letter";
        }

        return !Rune.IsWhiteSpace(rune) && reading.GetGlyph(rune.Value) == 0 ? $"{OrbFonts.Name(font)} has no letter for it" : null;
    }

    /// <summary>The script a character belongs to when it is one that needs shaping: Arabic, Hebrew, an Indic script or Thai.</summary>
    private static string? Shaped(Rune rune) => rune.Value switch
    {
        >= 0x0590 and <= 0x05FF or >= 0xFB1D and <= 0xFB4F => "Hebrew",
        >= 0x0600 and <= 0x06FF or >= 0x0750 and <= 0x077F or >= 0x0870 and <= 0x08FF or >= 0xFB50 and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF => "Arabic",
        >= 0x0900 and <= 0x0DFF => "An Indic script",
        >= 0x0E00 and <= 0x0E7F => "Thai",
        _ => null,
    };

    /// <summary>Whether a character is an emoji, or joins or styles one.</summary>
    private static bool Emoji(Rune rune) => rune.Value is (>= 0x1F000 and <= 0x1FAFF) or (>= 0x2600 and <= 0x27BF) or 0x200D or 0xFE0F;

    /// <summary>Centres one line's letters, from the first of them, on the text's middle.</summary>
    private static void Centre(List<(Rune Letter, SKPath Outline)> letters, int first)
    {
        if (first >= letters.Count)
        {
            return;
        }

        SKRect line = letters.Skip(first).Select(letter => letter.Outline.Bounds).Aggregate(SKRect.Union);
        foreach ((_, SKPath outline) in letters.Skip(first))
        {
            outline.Transform(SKMatrix.CreateTranslation(-line.MidX, 0));
        }
    }
}
