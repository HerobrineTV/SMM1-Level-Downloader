"""Splits the cannon tiles of each style into a mount (foot) and a whole barrel.
The barrel's back end is hidden in the mount, so it is completed by mirroring the
section just above the pivot ring below it."""
import sys, os
from PIL import Image

root, out = sys.argv[1], sys.argv[2]
for mode, folder, t, pivot in [("M1", "smb1", 16, 8), ("M3", "smb3", 16, 8), ("MW", "smw", 16, 8), ("WU", "nsmbu", 128, 77)]:
    sheet = Image.open(os.path.join(root, mode + ".png")).convert("RGBA")
    for color, row in [("black", 5), ("red", 6)]:
        tile = sheet.crop((5 * t, row * t, 6 * t, (row + 1) * t))
        foot = Image.new("RGBA", (t, t))
        foot.paste(tile.crop((0, pivot, t, t)), (0, pivot))
        # Barrel: top part, plus its lower section mirrored below the pivot as the closed back end.
        back = max(1, (t - pivot) * 3 // 4)
        barrel = Image.new("RGBA", (t, t))
        barrel.paste(tile.crop((0, 0, t, pivot)), (0, 0))
        section = tile.crop((0, pivot - back, t, pivot)).transpose(Image.FLIP_TOP_BOTTOM)
        barrel.alpha_composite(section, (0, pivot))
        os.makedirs(os.path.join(out, folder), exist_ok=True)
        foot.save(os.path.join(out, folder, f"cannon-{color}-mount.png"))
        barrel.save(os.path.join(out, folder, f"cannon-{color}-barrel.png"))
        print(folder, color)
