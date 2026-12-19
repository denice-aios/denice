// Copyright (c) Denice.ai. All rights reserved.

using System.Globalization;
using System.Numerics;
using System.Text;
using Denice.Abstractions.Contracts;
using Denice.Desktop.Boot;
using Denice.Desktop.Frames;
using Denice.TestHelpers;
using FluentAssertions;
using SkiaSharp;
using Xunit;

namespace Denice.CrossPlatform.Tests;

/// <summary>
/// The figures the orb's core becomes, on every OS (<see cref="OrbFigures"/>): the embedded AAIE mark on its coin, exactly
/// the mark's traced points; a logo's coin file, its points spread over its parts' faces; a logo flipping into a second, the
/// second's mark and points on the coin's back; a text in each of the four built-in fonts, each letter given the coin's
/// symbols' depth and the points spread over its front, back and sides, swaying, with no coin; text that needs shaping,
/// emoji and letters a font lacks refused with the character named; and an image's prebuilt point file, flat with no coin,
/// refused unless it has the orb's 12,000 points. The body places a flipping logo's points front then back as its coin
/// turns, and one figure into the next by the change.
/// </summary>
public sealed class OrbFigureTests
{
    private const double Close = 1e-3;

    public static TheoryData<string, string> Refusals() => new()
    {
        { "שלום", "'ש' (U+05E9): Hebrew needs shaping" },
        { "مرحبا", "(U+0645): Arabic needs shaping" },
        { "नमस्ते", "(U+0928): An Indic script needs shaping" },
        { "สวัสดี", "(U+0E2A): Thai needs shaping" },
        { "Hi 😀", "(U+1F600): emoji are not drawn in the orb" },
        { "中文", "'中' (U+4E2D): Noto Sans has no letter for it" },
        { "   ", "The text has nothing to write." },
        { new string('a', OrbLettering.MostLetters + 1), "at most 32 letters on 3 lines" },
        { "a\nb\nc\nd", "4 lines" },
    };

    [Fact]
    public void TheEmbeddedLogo_IsTheTracedAaieMarkOnItsCoin()
    {
        OrbFigure aaie = OrbFigures.Of(new OrbLogo(null));

        aaie.Should().BeSameAs(OrbFigure.Aaie);
        aaie.Coin.Should().BeSameAs(OrbCoin.Aaie);
        aaie.Back.Should().BeNull();
        aaie.Sways.Should().BeFalse();
        ReadOnlySpan<double> rest = aaie.Front.Rest;
        for (int index = 0; index < OrbParticles.CoreCount; index += 97)
        {
            OrbMark.MarkPoint point = OrbMark.Aaie[index];
            rest[index * 3].Should().BeApproximately(point.X * OrbBody.MarkSize, Close);
            rest[(index * 3) + 1].Should().BeApproximately(-point.Y * OrbBody.MarkSize, Close, "y up");
            rest[(index * 3) + 2].Should().BeApproximately(OrbCoin.Face * OrbBody.MarkSize, Close, "on the coin's face");
            aaie.Front.Light[index].Should().Be(point.Light);
        }
    }

    [Theory]
    [InlineData(OrbFont.NotoSans)]
    [InlineData(OrbFont.OpenDyslexic)]
    [InlineData(OrbFont.AtkinsonHyperlegibleNext)]
    [InlineData(OrbFont.Lexend)]
    public void AText_IsItsLettersGivenTheCoinsSymbolsDepth_ThePointsOverFrontBackAndSides_SwayingWithNoCoin(OrbFont font)
    {
        OrbFigure text = OrbFigures.Of(new OrbText("Denice", font));

        text.Coin.Should().BeNull("the coin is only for a logo");
        text.Sways.Should().BeTrue();
        double half = OrbLettering.Depth / 2 * OrbBody.MarkSize;
        int front = 0;
        int back = 0;
        int sides = 0;
        ReadOnlySpan<double> rest = text.Front.Rest;
        for (int index = 0; index < OrbParticles.CoreCount; index++)
        {
            Math.Abs(rest[index * 3]).Should().BeLessThanOrEqualTo(OrbBody.MarkSize + Close, "the text fits across the figure");
            Math.Abs(rest[(index * 3) + 1]).Should().BeLessThanOrEqualTo(OrbBody.MarkSize + Close);
            double z = rest[(index * 3) + 2];
            Math.Abs(z).Should().BeLessThanOrEqualTo(half + Close, "each letter is only as deep as the coin's symbols");
            front += z > half - Close ? 1 : 0;
            back += z < -half + Close ? 1 : 0;
            sides += Math.Abs(z) < half - Close ? 1 : 0;
            text.Front.Light[index].Should().Be(OrbScene.CoreLight);
        }

        front.Should().BeGreaterThan(OrbParticles.CoreCount / 4, "the letters' fronts take points");
        back.Should().BeGreaterThan(OrbParticles.CoreCount / 4, "and their backs");
        sides.Should().BeGreaterThan(OrbParticles.CoreCount / 50, "and their sides");
        rest.ToArray().Where((_, at) => at % 3 == 0).Max().Should().BeApproximately(OrbBody.MarkSize, OrbBody.MarkSize * 0.05, "the text's longer side spans the figure");
    }

    [Theory]
    [InlineData(OrbFont.NotoSans)]
    [InlineData(OrbFont.OpenDyslexic)]
    [InlineData(OrbFont.AtkinsonHyperlegibleNext)]
    [InlineData(OrbFont.Lexend)]
    public void EveryFont_IsBolderAtTheBoldWeight(OrbFont font)
    {
        using var regular = new SKFont(OrbFonts.Face(font, OrbWeight.Regular), 100);
        using var bold = new SKFont(OrbFonts.Face(font, OrbWeight.Bold), 100);

        Stem(bold).Should().BeGreaterThan(Stem(regular) * 1.15f, "the bold letter's stroke is thicker");
    }

    [Fact]
    public void AText_InASolidColour_LightsEveryPointInIt()
    {
        OrbFigure text = OrbFigures.Of(new OrbText("Hi", OrbFont.Lexend) { Colour = new OrbSolidColour(255, 128, 0) });

        text.Front.Light.ToArray().Should().OnlyContain(light => light == new SKColor(255, 128, 0));
    }

    [Fact]
    public void AText_InAGradient_RunsFromItsLeftColourToItsRightColour_AcrossItsPoints()
    {
        var left = new OrbSolidColour(0x60, 0x80, 0xFF);
        var right = new OrbSolidColour(0x28, 0xE0, 0xCC);
        OrbFigure text = OrbFigures.Of(new OrbText("2027", OrbFont.Lexend) { Weight = OrbWeight.Bold, Colour = new OrbGradient(left, right) });

        ReadOnlySpan<double> rest = text.Front.Rest;
        int leftmost = 0;
        int rightmost = 0;
        for (int index = 0; index < OrbParticles.CoreCount; index++)
        {
            leftmost = rest[index * 3] < rest[leftmost * 3] ? index : leftmost;
            rightmost = rest[index * 3] > rest[rightmost * 3] ? index : rightmost;
        }

        text.Front.Light[leftmost].Should().Be(new SKColor(0x60, 0x80, 0xFF));
        text.Front.Light[rightmost].Should().Be(new SKColor(0x28, 0xE0, 0xCC));
        double[] x = [.. text.Front.Rest.ToArray().Where((_, at) => at % 3 == 0)];
        int middle = Enumerable.Range(0, OrbParticles.CoreCount).MinBy(index => Math.Abs(x[index] - ((x[leftmost] + x[rightmost]) / 2)));
        text.Front.Light[middle].Green.Should().BeInRange(0xA8, 0xB8, "half way across, half way between");
    }

    [Fact]
    public void ATextOnTwoLines_PutsOneUnderTheOther()
    {
        OrbFigure text = OrbFigures.Of(new OrbText("Hi\nDenice", OrbFont.Lexend));

        double[] y = [.. text.Front.Rest.ToArray().Where((_, at) => at % 3 == 1)];
        y.Max().Should().BeGreaterThan(OrbBody.MarkSize * 0.3, "the first line is above the middle");
        y.Min().Should().BeLessThan(-OrbBody.MarkSize * 0.3, "the second below it");
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void ATextTheOrbCannotWrite_IsRefused_NamingTheCharacter(string text, string reason)
    {
        FluentActions.Invoking(() => OrbFigures.Of(new OrbText(text, OrbFont.NotoSans)))
            .Should().Throw<ArgumentException>().Where(error => error.Message.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    public void ALogosCoinFile_SpreadsThePointsOverItsPartsFaces_InTheirLight()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use(FigureFiles.Of(("logo.json", BootAssets.Read(BootAssets.Coin))));

        OrbFigure logo = OrbFigures.Of(new OrbLogo("logo.json"));

        logo.Coin!.Parts.Should().HaveCount(OrbCoin.Aaie.Parts.Count);
        logo.Sways.Should().BeFalse();
        float[] faces = [.. logo.Coin.Parts.Skip(1).Select(part => (part.Placement.Position.Z + (part.Depth.Amount / 2)) * (float)OrbBody.MarkSize)];
        HashSet<SKColor> lights = [.. logo.Coin.Parts.Skip(1).Select(part => part.Material.Color)];
        ReadOnlySpan<double> rest = logo.Front.Rest;
        for (int index = 0; index < OrbParticles.CoreCount; index++)
        {
            double z = rest[(index * 3) + 2];
            faces.Should().Contain(face => Math.Abs(face - z) < Close, "every point lies on a part's front face");
            lights.Should().Contain(logo.Front.Light[index]);
        }
    }

    [Fact]
    public void ALogoThatFlips_HasTheSecondLogosMarkAndPointsOnTheCoinsBack()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use(FigureFiles.Of(("logo.json", BootAssets.Read(BootAssets.Coin))));

        OrbFigure flip = OrbFigures.Of(new OrbLogoFlip(new OrbLogo(null), new OrbLogo("logo.json")));
        OrbFigure back = OrbFigures.Of(new OrbLogo("logo.json"));

        flip.Front.Should().BeSameAs(OrbFigure.Aaie.Front);
        flip.Back.Should().NotBeNull();
        flip.Coin!.Parts.Should().HaveCount(OrbCoin.Aaie.Parts.Count + back.Coin!.Parts.Count - 1, "one body serves both faces");
        flip.Coin.Parts.Skip(OrbCoin.Aaie.Parts.Count).Should().OnlyContain(part => part.Placement.Position.Z < 0, "the second mark stands out of the back");
        ReadOnlySpan<double> turned = flip.Back!.Rest;
        ReadOnlySpan<double> plain = back.Front.Rest;
        for (int at = 0; at < turned.Length; at += 3)
        {
            turned[at].Should().BeApproximately(-plain[at], Close, "turned half a turn about the upright axis");
            turned[at + 1].Should().BeApproximately(plain[at + 1], Close);
            turned[at + 2].Should().BeApproximately(-plain[at + 2], Close);
        }
    }

    [Fact]
    public void TheBody_PlacesAFlippingLogoFrontThenBack_AsItsCoinTurns()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use(FigureFiles.Of(("logo.json", BootAssets.Read(BootAssets.Coin))));
        OrbFigure flip = OrbFigures.Of(new OrbLogoFlip(new OrbLogo(null), new OrbLogo("logo.json")));
        OrbFigure back = OrbFigures.Of(new OrbLogo("logo.json"));
        OrbBody body = OrbBody.Create(OrbParticles.Create(), OrbMotion.Stored);
        body.Move(OrbPose.AtRest(OrbLook.Idle));

        body.Place(1, Matrix4x4.Identity, new FigurePlace(flip, 0, 0));
        Farthest(body.Core, flip.Front.Rest).Should().BeLessThan(Close, "facing the viewer it is its front logo");

        body.Place(1, Matrix4x4.Identity, new FigurePlace(flip, OrbShowingBeats.FlipTurns, 0));
        Farthest(body.Core, back.Front.Rest).Should().BeLessThan(Close, "turned half a turn it is the second logo, the right way round");
        body.FigureLight.ToArray().Should().Equal(back.Front.Light.ToArray());
        new FigurePlace(flip, 0.25, 0).Flipped.Should().BeApproximately(0.5, 1e-9, "side on it is half way");
    }

    [Fact]
    public void TheBody_ChangesOneFigureIntoTheNext_ByTheChange()
    {
        OrbFigure text = OrbFigures.Of(new OrbText("Hi", OrbFont.NotoSans));
        OrbBody body = OrbBody.Create(OrbParticles.Create(), OrbMotion.Stored);
        body.Move(OrbPose.AtRest(OrbLook.Idle));
        var before = new FigurePlace(OrbFigure.Aaie, 0, 0);

        body.Place(1, Matrix4x4.Identity, new FigurePlace(text, 0, 0), before, 0);
        Farthest(body.Core, OrbFigure.Aaie.Front.Rest).Should().BeLessThan(Close, "the change has not begun");
        body.Place(1, Matrix4x4.Identity, new FigurePlace(text, 0, 0), before, 1);
        Farthest(body.Core, text.Front.Rest).Should().BeLessThan(Close, "the change is done");
    }

    [Fact]
    public void AnImagesPointFile_IsFlatWithNoCoin_AndMustHaveTheOrbsPoints()
    {
        using TestLayer t = TestLookup.Begin(Unfaked.Production).Use(FigureFiles.Of(
            ("image.json", PointFile(OrbParticles.CoreCount)),
            ("short.json", PointFile(OrbParticles.CoreCount - 1)),
            ("broken.json", "{ not json"u8.ToArray())));

        OrbFigure image = OrbFigures.Of(new OrbImage("image.json"));

        image.Coin.Should().BeNull();
        image.Sways.Should().BeFalse();
        image.Front.Rest.ToArray().Where((_, at) => at % 3 == 2).Should().OnlyContain(z => z == 0, "an image lies flat");
        image.Front.Light.ToArray().Should().Contain([new SKColor(255, 0, 0), new SKColor(0, 0, 255)]);
        FluentActions.Invoking(() => OrbFigures.Of(new OrbImage("short.json"))).Should().Throw<InvalidDataException>().WithMessage("*11999 points, not the orb's 12000*");
        FluentActions.Invoking(() => OrbFigures.Of(new OrbImage("broken.json"))).Should().Throw<InvalidDataException>().WithMessage("*is not what the orb shows*");
        FluentActions.Invoking(() => OrbFigures.Of(new OrbImage("missing.json"))).Should().Throw<FileNotFoundException>();
    }

    // The width of a font's lower-case l: the thickness of its stroke.
    private static float Stem(SKFont font)
    {
        using SKPath? l = font.GetGlyphPath(font.GetGlyph('l'));
        return l?.Bounds.Width ?? 0;
    }

    // A point file in the AAIE mark's format: a red half and a blue half of a 100-pixel square.
    private static byte[] PointFile(int count)
    {
        var points = new StringBuilder();
        for (int index = 0; index < count; index++)
        {
            points.Append(CultureInfo.InvariantCulture, $"{(index == 0 ? string.Empty : ",")}[\"{(index % 2 == 0 ? "r" : "b")}\",{index % 100},{(index / 100) % 100}]");
        }

        return Encoding.UTF8.GetBytes($"{{\"centre\":50,\"half\":50,\"light\":{{\"r\":[255,0,0],\"b\":[0,0,255]}},\"points\":[{points}]}}");
    }

    private static double Farthest(ReadOnlySpan<double> placed, ReadOnlySpan<double> expected)
    {
        double farthest = 0;
        for (int at = 0; at < placed.Length; at++)
        {
            farthest = Math.Max(farthest, Math.Abs(placed[at] - expected[at]));
        }

        return farthest;
    }
}
