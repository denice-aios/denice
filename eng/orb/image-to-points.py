#!/usr/bin/env python3
"""Converts a picture (PNG) into the orb's point format, ahead of time, so Denice shows it without decoding a picture.

Tim, Dec 15: "images are converted ahead of time (bake time) into the logo's point format (12,000 coloured points) by a repo
tool from PNG; Denice loads only point files." The output is the AAIE mark's point format (src/Denice.Desktop/Boot/
aaie-mark.json), which Denice reads for an orb image (Abstractions OrbImage, Desktop Frames/OrbFigures):

  {"source": ..., "centre": c, "half": h, "light": {"<name>": [r, g, b], ...}, "points": [["<name>", x, y], ...]}

with exactly 12,000 points (the orb's core points, OrbParticles.CoreCount), in the picture's pixels, y down from its top,
the picture centred in a square c +- h across, so it keeps its shape. Each point is drawn at a pixel with a chance as
strong as the pixel is opaque (alpha-weighted), at a random place inside it, from a fixed seed, so the same picture always
gives the same points. Each point's colour is its pixel's, quantised to a palette of at most --colours colours (each named
c0, c1, ...), its light in the orb.

Usage: image-to-points.py <in.png> <out.json> [--colours N] [--seed S]
"""
import argparse
import json
import random
import sys

from PIL import Image

POINTS = 12000      # the orb's core points (OrbParticles.CoreCount)
OPAQUE = 8          # alpha below which a pixel takes no point
MOST_SIDE = 1000    # pictures larger than this on their longer side are read at this size


def read(path):
    image = Image.open(path).convert("RGBA")
    scale = min(1.0, MOST_SIDE / max(image.width, image.height))
    if scale < 1.0:
        image = image.resize((max(1, round(image.width * scale)), max(1, round(image.height * scale))), Image.LANCZOS)
    return image


def palette(image, colours):
    # One palette for the whole picture, from its opaque pixels only, so a transparent ground takes no colour.
    flat = Image.new("RGB", image.size)
    flat.paste(image, mask=image.split()[3])
    quantised = flat.quantize(colors=colours, method=Image.Quantize.MEDIANCUT)
    rgb = quantised.getpalette()[: colours * 3]
    return quantised, [rgb[i:i + 3] for i in range(0, len(rgb), 3)]


def sample(image, quantised, seed):
    alpha = image.split()[3].load()
    index = quantised.load()
    weights, pixels = [], []
    for y in range(image.height):
        for x in range(image.width):
            a = alpha[x, y]
            if a >= OPAQUE:
                weights.append(a)
                pixels.append((x, y))
    if not pixels:
        raise SystemExit("image-to-points: the picture has no opaque pixel to put a point on.")
    draws = random.Random(seed)
    chosen = draws.choices(pixels, weights=weights, k=POINTS)
    return [(index[x, y], x + draws.random(), y + draws.random()) for x, y in chosen]


def main(argv):
    parser = argparse.ArgumentParser(description="Converts a PNG into the orb's 12,000-point format.")
    parser.add_argument("picture")
    parser.add_argument("out")
    parser.add_argument("--colours", type=int, default=32, help="the most colours the points take (default 32)")
    parser.add_argument("--seed", type=int, default=11, help="the draws' seed (default 11)")
    args = parser.parse_args(argv)
    if not 1 <= args.colours <= 256:
        raise SystemExit("image-to-points: --colours is 1 to 256.")

    image = read(args.picture)
    quantised, rgb = palette(image, args.colours)
    points = sample(image, quantised, args.seed)
    side = max(image.width, image.height)
    left, top = (side - image.width) / 2, (side - image.height) / 2
    used = sorted({colour for colour, _, _ in points})
    data = {
        "source": f"eng/orb/image-to-points.py from {args.picture.split('/')[-1]}, seed {args.seed}",
        "centre": side / 2,
        "half": side / 2,
        "light": {f"c{c}": rgb[c] for c in used},
        "points": [[f"c{c}", round(x + left, 1), round(y + top, 1)] for c, x, y in points],
    }
    with open(args.out, "w", encoding="utf-8") as out:
        out.write("{\n")
        out.write(f'  "source": {json.dumps(data["source"])},\n')
        out.write(f'  "centre": {data["centre"]:g},\n')
        out.write(f'  "half": {data["half"]:g},\n')
        out.write(f'  "light": {json.dumps(data["light"], separators=(",", ":"))},\n')
        out.write('  "points": [\n')
        out.write(",\n".join(f"    {json.dumps(point, separators=(',', ':'))}" for point in data["points"]))
        out.write("\n  ]\n}\n")
    print(f"image-to-points: {len(points)} points in {len(used)} colours -> {args.out}")


if __name__ == "__main__":
    main(sys.argv[1:])
