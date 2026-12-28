// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Denice.Abstractions.Contracts;
using Denice.Composition;
using Denice.Desktop.Boot;
using SkiaSharp;

namespace Denice.Desktop.Frames;

/// <summary>
/// Makes the figure the orb's core becomes (<see cref="OrbFigure"/>) for what a showing asks (<see cref="OrbContent"/>): a
/// logo's coin file read as the coin's shapes (the embedded aaie-coin.json's shape) with the core's points spread over its
/// parts' faces, or the embedded AAIE mark and coin; a logo that flips, its second logo on the coin's back; a text's
/// letters, the points spread over their fronts, backs and sides (<see cref="OrbLettering"/>, <see cref="OrbOutlines"/>);
/// or an image's prebuilt point file, in the AAIE mark's point format (aaie-mark.json, made ahead of time by
/// eng/orb/image-to-points.py), flat with no coin. A file's path is taken from the current directory. Denice never decodes
/// a picture as it runs. Made on the asker's thread, before the showing joins the stack. Each figure made is new, its coin
/// its own, and its caller owns it.
/// </summary>
internal static class OrbFigures
{
    // The seed the points are spread with, so the same shapes always give the same figure.
    private const uint SpreadSeed = 37;

    /// <summary>Makes the figure for a showing's content.</summary>
    /// <param name="content">What the showing shows.</param>
    /// <returns>The figure, which its caller owns.</returns>
    /// <exception cref="ArgumentException">The content cannot be shown: a text that cannot be written, or an unknown content.</exception>
    /// <exception cref="InvalidDataException">A file is not what it should be.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    internal static OrbFigure Of(OrbContent content) => content switch
    {
        OrbLogo logo => Logo(logo),
        OrbLogoFlip flip => Flip(flip),
        OrbText text => Text(text),
        OrbImage image => Image(image),
        _ => throw new ArgumentException("The orb has no figure for this content.", nameof(content)),
    };

    /// <summary>
    /// Makes the figure for a showing's content, or says why it cannot be made: the content cannot be shown, or a file is not
    /// what it should be, cannot be read or may not be read (<see cref="Of"/>).
    /// </summary>
    /// <param name="content">What the showing shows.</param>
    /// <param name="why">Why it cannot be made, or <see langword="null"/> when it was.</param>
    /// <returns>The figure, which its caller owns, or <see langword="null"/> when it cannot be made.</returns>
    internal static OrbFigure? TryOf(OrbContent content, out string? why)
    {
        try
        {
            why = null;
            return Of(content);
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            why = error.Message;
            return null;
        }
    }

    /// <summary>Gets the word a showing's content is named by in the run's output: logo, flip, text or image.</summary>
    /// <param name="content">The content.</param>
    /// <returns>The word.</returns>
    internal static string Kind(OrbContent content) => content switch
    {
        OrbLogo => "logo",
        OrbLogoFlip => "flip",
        OrbText => "text",
        OrbImage => "image",
        _ => "unknown",
    };

    // A logo flipping into a second: each logo's data is read once, and both its points and its marks on the new coin come
    // from that one read; the coin with both marks shares no part with any other figure's coin.
    private static OrbFigure Flip(OrbLogoFlip flip)
    {
        ArgumentNullException.ThrowIfNull(flip);
        return CoinData(flip.Front, front => CoinData(flip.Back, back =>
            OrbFigure.Flipping(Face(flip.Front, front), Face(flip.Back, back), OrbCoin.Flip(front, back), OrbMotion.Stored.Core)));
    }

    // Reads a logo's coin data, its file's or the embedded AAIE coin's, as what it holds.
    private static T CoinData<T>(OrbLogo logo, Func<JsonElement, T> read)
    {
        if (logo.File is { } file)
        {
            return Read(file, read);
        }

        using JsonDocument data = BootAssets.ReadJson(BootAssets.Coin);
        return read(data.RootElement);
    }

    // A logo's points from its coin data: the AAIE mark's shared points, or those spread over the parts of a coin read from
    // the data for them alone and released once spread.
    private static OrbFigure.Side Face(OrbLogo logo, JsonElement data)
    {
        if (logo.File is not { } file)
        {
            return OrbFigure.Aaie;
        }

        using OrbCoin coin = OrbCoin.Read(data);
        return OrbFigure.Side.Of(Points(coin, file), Matrix4x4.Identity, OrbMotion.Stored.Core);
    }

    private static OrbFigure Logo(OrbLogo logo)
    {
        ArgumentNullException.ThrowIfNull(logo);
        if (logo.File is not { } file)
        {
            return OrbFigure.CreateAaie();
        }

        OrbCoin coin = Read(file, OrbCoin.Read);
        FigurePoint[] points;
        try
        {
            points = Points(coin, file);
        }
        catch
        {
            coin.Dispose();
            throw;
        }

        return OrbFigure.Create(points, coin, sways: false, OrbMotion.Stored.Core);
    }

    // A logo's points, spread over its coin's marks: every part but the coin's body.
    private static FigurePoint[] Points(OrbCoin coin, string file) =>
        coin.Parts.Count < 2
            ? throw new InvalidDataException($"The logo {file} has no parts on its coin's body.")
            : OrbOutlines.Sample([.. coin.Parts.Skip(1)], OrbParticles.CoreCount, sides: false, SpreadSeed);

    private static OrbFigure Text(OrbText text)
    {
        // The letters are only spread over: their points are the figure's, and the shapes are released once spread.
        IReadOnlyList<ShapeObject> letters = OrbLettering.Shapes(text.Text, text.Font, text.Weight, OrbScene.CoreLight);
        FigurePoint[] points;
        try
        {
            points = Lit(OrbOutlines.Sample(letters, OrbParticles.CoreCount, sides: true, SpreadSeed), text.Colour);
        }
        finally
        {
            foreach (ShapeObject letter in letters)
            {
                letter.Dispose();
            }
        }

        return OrbFigure.Create(points, coin: null, sways: true, OrbMotion.Stored.Core);
    }

    /// <summary>
    /// A text's points in its colour: one solid colour, or a gradient from left to right across the letters, each point by
    /// where it lies between the text's leftmost and rightmost points, on its faces and sides alike; none keeps the core's light.
    /// </summary>
    private static FigurePoint[] Lit(FigurePoint[] points, OrbColour? colour)
    {
        if (colour is null)
        {
            return points;
        }

        (OrbSolidColour left, OrbSolidColour right) = colour switch
        {
            OrbGradient gradient => (gradient.Left, gradient.Right),
            OrbSolidColour solid => (solid, solid),
            _ => throw new ArgumentException("The orb has no such colour.", nameof(colour)),
        };
        float leftmost = points.Min(point => point.At.X);
        float width = Math.Max(points.Max(point => point.At.X) - leftmost, 1e-6f);
        return [.. points.Select(point => point with { Light = Between(left, right, (point.At.X - leftmost) / width) })];
    }

    private static SKColor Between(OrbSolidColour left, OrbSolidColour right, float share) => new(
        (byte)Math.Round(left.Red + ((right.Red - left.Red) * share)),
        (byte)Math.Round(left.Green + ((right.Green - left.Green) * share)),
        (byte)Math.Round(left.Blue + ((right.Blue - left.Blue) * share)));

    private static OrbFigure Image(OrbImage image)
    {
        OrbMark points = Read(image.File, OrbMark.Read);
        if (points.Count != OrbParticles.CoreCount)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The image {image.File} has {points.Count} points, not the orb's {OrbParticles.CoreCount}."));
        }

        return OrbFigure.Create(OrbFigure.Traced(points, 0), coin: null, sways: false, OrbMotion.Stored.Core);
    }

    /// <summary>Reads a JSON file, from the current directory, as what it holds.</summary>
    private static T Read<T>(string file, Func<JsonElement, T> read)
    {
        string full = Path.GetFullPath(file, ServiceLookup.Get<IEnvironment>().GetCurrentDirectory());
        byte[] bytes = ServiceLookup.Get<IFileReader>().ReadAllBytes(full);
        try
        {
            using JsonDocument data = JsonDocument.Parse(bytes);
            return read(data.RootElement);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new InvalidDataException($"The file {full} is not what the orb shows: {error.Message}", error);
        }
    }
}
