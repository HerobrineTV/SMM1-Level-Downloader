"""Splits the cannon tile of each style into the cannon body and its feet.

The body (barrel with the pivot bolt) is the full-width upper part of the tile, the feet are the
narrower rows below it. The body turns around the bolt; the feet stay on their surface.
Rows are counted in 16ths of the tile (NSMBU tiles are 128 px)."""
import sys, os
from PIL import Image

root, out = sys.argv[1], sys.argv[2]
# style: (sheet, folder, tile size, first row of the feet)
for mode, folder, t, feet in [("M1", "smb1", 16, 11), ("M3", "smb3", 16, 12), ("MW", "smw", 16, 11), ("WU", "nsmbu", 128, 12)]:
    sheet = Image.open(os.path.join(root, mode + ".png")).convert("RGBA")
    split = feet * t // 16
    for color, row in [("black", 5), ("red", 6)]:
        tile = sheet.crop((5 * t, row * t, 6 * t, (row + 1) * t))
        body = Image.new("RGBA", (t, t))
        body.paste(tile.crop((0, 0, t, split)), (0, 0))
        mount = Image.new("RGBA", (t, t))
        mount.paste(tile.crop((0, split, t, t)), (0, split))
        os.makedirs(os.path.join(out, folder), exist_ok=True)
        body.save(os.path.join(out, folder, f"cannon-{color}-barrel.png"))
        mount.save(os.path.join(out, folder, f"cannon-{color}-mount.png"))
        print(folder, color)
