"""Splits the cannon tile of each style into the cannon barrel and its foot.

The foot (the bracket holding the pivot bolt and the narrow base) is taken out of the
tile and saved on its own. Where the foot covered the barrel, the hole is filled from
the barrel itself: each missing pixel takes the barrel colour next to it in the same
row, and the barrel's open bottom is closed with its outline colour. The barrel turns
around the bolt in the viewer; the foot stays on its surface and is drawn over it.

usage: cannonparts.py <monster sheet folder> <custom sprite folder>"""
import colorsys
import os
import sys

from PIL import Image

root, out = sys.argv[1], sys.argv[2]


def retro_foot_mask(t, px, mode):
    """16 px styles: the base (rows 14-15), plus the bolt bracket (cols 5-10 from row 4) in
    SMB3/SMW. The tapering rows 11-13 above the base are the barrel's rounded back end."""
    mask = set()
    for y in range(t):
        for x in range(t):
            if px[x, y][3] < 128:
                continue
            if y >= 14:
                mask.add((x, y))
            elif mode in ("M3", "MW") and 4 <= y and 5 <= x <= 10:
                mask.add((x, y))
            # SMB1: the round holder around the bolt (cols 4-11 from row 4) and its legs.
            elif mode == "M1" and 4 <= y and (4 <= x <= 11 or (y == 10 and x in (3, 12))):
                mask.add((x, y))
    return mask


def nsmbu_foot_mask(t, black_px):
    """NSMBU: the grey bracket. It is found on the black cannon, where it is clearly lighter
    than the barrel, and used for both colours (same shape and place)."""
    mask = set()
    for y in range(t * 5 // 16, t):
        for x in range(t):
            r, g, b, a = black_px[x, y]
            if a < 128:
                continue
            h, s, v = colorsys.rgb_to_hsv(r / 255, g / 255, b / 255)
            if v > 0.28:
                mask.add((x, y))
    # Close small gaps (dark bolt slot, anti-aliased edge) inside each row of the bracket.
    for y in range(t):
        xs = [x for x in range(t) if (x, y) in mask]
        if xs:
            for x in range(min(xs) - 2, max(xs) + 3):
                if 0 <= x < t and black_px[x, y][3] >= 128:
                    mask.add((x, y))
    # Grow it upwards by 3 px to take the bracket's soft rim along.
    for (x, y) in list(mask):
        for d in (1, 2, 3):
            if y - d >= 0 and black_px[x, y - d][3] >= 128:
                mask.add((x, y - d))
    return mask


def fill_row_gaps(barrel, mask, t, bottom):
    """Fills masked pixels above `bottom` from the nearest barrel pixels in the same row."""
    px = barrel.load()
    for y in range(bottom):
        row = [x for x in range(t) if (x, y) in mask]
        for x in row:
            left = next((px[i, y] for i in range(x - 1, -1, -1) if (i, y) not in mask and px[i, y][3] >= 128), None)
            right = next((px[i, y] for i in range(x + 1, t) if (i, y) not in mask and px[i, y][3] >= 128), None)
            if left and right:
                # The middle of the barrel is its body colour: take the darker neighbour (no stripes).
                px[x, y] = min(left, right, key=lambda p: p[0] + p[1] + p[2])
            elif left or right:
                px[x, y] = left or right


def fill_column_gaps(barrel, mask, t):
    """NSMBU: fills a hole pixel only where the barrel is on both sides of it in its row, with
    the barrel's own shading from just above the hole in the same column (smooth 3D body)."""
    px = barrel.load()
    filled = set()
    for y in range(t):
        for x in range(t):
            if (x, y) not in mask:
                continue
            left = any((i, y) not in mask and px[i, y][3] >= 128 for i in range(0, x))
            right = any((i, y) not in mask and px[i, y][3] >= 128 for i in range(x + 1, t))
            if not (left and right):
                continue
            # Skip the bracket's soft rim: take the barrel 10 px above the edge of the hole.
            edge = next((j for j in range(y - 1, -1, -1) if (x, j) not in mask), None)
            above = px[x, max(0, edge - 10)] if edge is not None else None
            if above and above[3] >= 128:
                px[x, y] = above
                filled.add((x, y))
    # Smooth the filled pixels along each row so the bracket's anti-aliased edge leaves no stripes.
    src = barrel.copy().load()
    for (x, y) in filled:
        near = [src[i, y] for i in range(x - 8, x + 9) if 0 <= i < t and src[i, y][3] >= 128]
        px[x, y] = tuple(sum(p[k] for p in near) // len(near) for k in range(4))


for mode, folder, t in[("M1", "smb1", 16), ("M3", "smb3", 16), ("MW", "smw", 16), ("WU", "nsmbu", 128)]:
    sheet = Image.open(os.path.join(root, mode + ".png")).convert("RGBA")
    black_tile = sheet.crop((5 * t, 5 * t, 6 * t, 6 * t))
    for color, row in [("black", 5), ("red", 6)]:
        tile = sheet.crop((5 * t, row * t, 6 * t, (row + 1) * t))
        px = tile.load()
        mask = nsmbu_foot_mask(t, black_tile.load()) if mode == "WU" else retro_foot_mask(t, px, mode)

        foot = Image.new("RGBA", (t, t))
        barrel = tile.copy()
        fpx, bpx = foot.load(), barrel.load()
        for (x, y) in mask:
            fpx[x, y] = px[x, y]
            bpx[x, y] = (0, 0, 0, 0)

        if mode == "WU":
            fill_column_gaps(barrel, mask, t)
        else:
            fill_row_gaps(barrel, mask, t, 14)
            # Close the back end with the outline colour (the barrel's left edge).
            outline = px[1, 10]
            for x in range(t):
                if bpx[x, 13][3] >= 128:
                    bpx[x, 13] = outline

        os.makedirs(os.path.join(out, folder), exist_ok=True)
        barrel.save(os.path.join(out, folder, f"cannon-{color}-barrel.png"))
        foot.save(os.path.join(out, folder, f"cannon-{color}-mount.png"))
        print(folder, color, len(mask), "foot pixels")
