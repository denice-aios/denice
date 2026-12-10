#!/usr/bin/env python3
"""Traces the Adaptive AI Enterprise mark's parts into the coin's shapes (src/Denice.Desktop/Boot/aaie-coin.json).

The source art is AAIE-logo-assembled-02.svg: each part (the six-ring spine, the crown support, five leaves and five
icons) is its own embedded picture at its own place; the enterprise circle is left out, as the orb's own sphere stands for
it. Each part's opaque pixels are traced into closed outlines (marching squares), thinned to the corners that matter
(Douglas-Peucker) and written as smooth curve outlines (cubic Beziers through the kept points, Catmull-Rom handles), in
the mark file's units: 0..999 across, the same frame as aaie-mark.json. Each part is written as a shape (the orb's shape model: a base, one way of giving it depth, a material at an opacity, and
where it stands): its outline a symbol, extruded into the coin's face, the icons raised above the leaves; and the coin's
own body, a glass disc as wide as the enterprise circle, which the parts stand on.
Usage: trace-aaie-coin.py <svg> <out.json>
"""
import base64, io, json, math, re, sys
from PIL import Image

SVG_SIZE = 1254.0
MARK = 1000.0
TOLERANCE = 0.9   # mark units a kept outline may pass from a pixel edge it leaves out
SMALLEST = 12.0   # mark units squared: specks are dropped
LIGHT = {"n": [96, 128, 255], "t": [40, 224, 204], "w": [236, 246, 255]}

# The coin, in the mark's half-widths: its body's thickness, each part's relief on its face, the icons' above the leaves.
BODY = 0.10
RELIEF = 0.035
RAISED = 0.02
MATERIAL = {"n": {"kind": "solid", "opacity": 0.94}, "t": {"kind": "solid", "opacity": 0.92}, "w": {"kind": "glow", "opacity": 1.0}}

def parts(svg):
    for m in re.finditer(r'<image id="([^"]+)" x="([^"]+)" y="([^"]+)" width="([^"]+)" height="([^"]+)"[^>]*?href="data:image/png;base64,([^"]+)"', svg):
        name, x, y, w, h, data = m.groups()
        yield name, float(x), float(y), float(w), float(h), Image.open(io.BytesIO(base64.b64decode(data))).convert("RGBA")

def fitted(image, w, h):
    # preserveAspectRatio xMidYMid meet: the picture fitted into its box, centred.
    scale = min(w / image.width, h / image.height)
    return scale, (w - image.width * scale) / 2, (h - image.height * scale) / 2

def mask(image, step, split_on_white):
    # Opaque pixels; in a coloured part, its white lines part it (the spine's six rings), so each piece is its own outline.
    small = image.resize((max(2, image.width // step), max(2, image.height // step)), Image.BILINEAR)
    px = small.load()
    inside = lambda c: c[3] >= 128 and not (split_on_white and min(c[0], c[1], c[2]) > 170)
    return small.width, small.height, [[inside(px[x, y]) for x in range(small.width)] for y in range(small.height)], small

def colour(small, grid):
    px = small.load(); r = g = b = n = 0
    for y, row in enumerate(grid):
        for x, on in enumerate(row):
            if on:
                c = px[x, y]; r += c[0]; g += c[1]; b += c[2]; n += 1
    r, g, b = r / n, g / n, b / n
    if r > 180 and g > 180 and b > 180:
        return "w"
    return "t" if g > r + 40 and g > b - 30 else "n"

def contours(w, h, grid):
    # Edges between an inside pixel and an outside one, walked into closed loops (inside on the left).
    on = lambda x, y: 0 <= x < w and 0 <= y < h and grid[y][x]
    edges = {}
    for y in range(h):
        for x in range(w):
            if not grid[y][x]:
                continue
            if not on(x, y - 1): edges[(x + 1, y)] = (x, y)
            if not on(x, y + 1): edges[(x, y + 1)] = (x + 1, y + 1)
            if not on(x - 1, y): edges[(x, y)] = (x, y + 1)
            if not on(x + 1, y): edges[(x + 1, y + 1)] = (x + 1, y)
    loops = []
    while edges:
        start, nxt = edges.popitem(); loop = [start]
        while nxt != start and nxt in edges:
            loop.append(nxt); nxt = edges.pop(nxt)
        if len(loop) >= 4:
            loops.append(loop)
    return loops

def simplify(points, tol):
    if len(points) < 3:
        return points
    (ax, ay), (bx, by) = points[0], points[-1]
    dx, dy = bx - ax, by - ay; length = math.hypot(dx, dy) or 1e-9
    far, at = -1.0, 0
    for i in range(1, len(points) - 1):
        px, py = points[i]
        d = abs((px - ax) * dy - (py - ay) * dx) / length if length > 1e-9 else math.hypot(px - ax, py - ay)
        if d > far:
            far, at = d, i
    if far <= tol:
        return [points[0], points[-1]]
    return simplify(points[:at + 1], tol)[:-1] + simplify(points[at:], tol)

def area(points):
    return 0.5 * sum(points[i][0] * points[(i + 1) % len(points)][1] - points[(i + 1) % len(points)][0] * points[i][1] for i in range(len(points)))

def curve(points):
    # A closed curve outline through the points: cubic Beziers with Catmull-Rom handles (a sixth of the way to each neighbour).
    n = len(points); f = lambda v: f"{v:.1f}".rstrip("0").rstrip(".")
    d = [f"M{f(points[0][0])} {f(points[0][1])}"]
    for i in range(n):
        p0, p1, p2, p3 = points[i - 1], points[i], points[(i + 1) % n], points[(i + 2) % n]
        c1 = (p1[0] + (p2[0] - p0[0]) / 6, p1[1] + (p2[1] - p0[1]) / 6)
        c2 = (p2[0] - (p3[0] - p1[0]) / 6, p2[1] - (p3[1] - p1[1]) / 6)
        d.append(f"C{f(c1[0])} {f(c1[1])} {f(c2[0])} {f(c2[1])} {f(p2[0])} {f(p2[1])}")
    return "".join(d) + "Z"

def main(svg_path, out_path):
    svg = open(svg_path).read(); out = []
    for name, x, y, w, h, image in parts(svg):
        scale, ox, oy = fitted(image, w, h)
        step = max(1, int(round(1 / (scale * MARK / SVG_SIZE))))  # about one pixel per mark unit
        gw, gh, grid, small = mask(image, step, not name.startswith("icon-"))
        unit = image.width / gw * scale * MARK / SVG_SIZE
        to_mark = lambda p: ((x + ox) * MARK / SVG_SIZE + p[0] * unit, (y + oy) * MARK / SVG_SIZE + p[1] * unit)
        loops = []
        for loop in contours(gw, gh, grid):
            pts = [to_mark(p) for p in loop]
            pts = simplify(pts + [pts[0]], TOLERANCE)[:-1]
            if len(pts) >= 3 and abs(area(pts)) >= SMALLEST:
                loops.append(pts)
        if not loops:
            continue
        light = colour(small, grid)
        raised = name.startswith("icon-")
        depth = RAISED if raised else RELIEF
        z = BODY / 2 + (RELIEF if raised else 0) + depth / 2
        out.append({"name": name, "light": light,
                    "base": {"kind": "symbol", "svg": "".join(curve(p) for p in loops)},
                    "depth": {"kind": "extrude", "amount": depth}, "at": [0, 0, round(z, 4)], "material": MATERIAL[light]})
    body = {"name": "coin-body", "light": "n", "base": {"kind": "circle", "radius": round(588 * MARK / SVG_SIZE / 499, 4)},
            "depth": {"kind": "extrude", "amount": BODY}, "at": [0, 0, 0], "material": {"kind": "glass", "opacity": 0.35}}
    data = {"source": "AAIE-logo-assembled-02.svg, each embedded part traced by eng/orb/trace-aaie-coin.py; the enterprise circle is the coin's body",
            "centre": 500, "half": 499, "light": LIGHT, "parts": [body] + out}
    with open(out_path, "w") as f:
        json.dump(data, f, indent=1)
        f.write("\n")

if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
