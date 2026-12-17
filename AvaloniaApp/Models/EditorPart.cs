namespace SMMDownloader.Avalonia.Models;

/// <summary>
/// One course part of the Super Mario Maker editor as it is stored in save.dat (one id byte per part).
/// The ids were mapped by loading edited saves in the game and reading the editor palette.
/// </summary>
public sealed record EditorPart(int Id, string English, string German)
{
    /// <summary>
    /// All 60 parts, in the order of the default editor palette (5 rows of 12).
    /// Other ids are not parts: 0x20 and 0x22 crash the game, 0x30 and 0x37 repeat
    /// Hammer Bro and Cloud Block, 0x33 shows an empty slot.
    /// </summary>
    public static readonly IReadOnlyList<EditorPart> All =
    [
        new(0x00, "Brick Block", "Steinblock"),
        new(0x01, "? Block", "?-Block"),
        new(0x02, "Hard Block", "Harter Block"),
        new(0x0D, "Ground", "Boden"),
        new(0x0E, "Pipe", "Röhre"),
        new(0x09, "Super Mushroom", "Superpilz"),
        new(0x19, "Coin", "Münze"),
        new(0x15, "Trampoline", "Trampolin"),
        new(0x1A, "Goomba", "Gumba"),
        new(0x1B, "Koopa Troopa", "Koopa"),
        new(0x1F, "Piranha Plant", "Piranha-Pflanze"),
        new(0x25, "Wings", "Flügel"),

        new(0x24, "Lakitu", "Lakitu"),
        new(0x1D, "Spiny", "Stachi"),
        new(0x12, "Lift", "Plattform"),
        new(0x0A, "Fire Flower", "Feuerblume"),
        new(0x0B, "Super Star", "Superstern"),
        new(0x0C, "1-Up Mushroom", "1-Up-Pilz"),
        new(0x18, "Bill Blaster", "Kugelwilli-Kanone"),
        new(0x29, "Blooper", "Blooper"),
        new(0x32, "Cheep Cheep", "Cheep-Cheep"),
        new(0x3A, "Spike Trap", "Stachelfalle"),
        new(0x10, "Semisolid Platform", "Halbfeste Plattform"),
        new(0x1E, "Hammer Bro", "Hammer-Bruder"),

        new(0x1C, "Buzzy Beetle", "Buzzy Beetle"),
        new(0x23, "Thwomp", "Wummp"),
        new(0x27, "Lava Bubble", "Lavablase"),
        new(0x2D, "Bowser", "Bowser"),
        new(0x04, "Note Block", "Notenblock"),
        new(0x14, "Lava Lift", "Lava-Floß"),
        new(0x17, "Fire Bar", "Feuerstab"),
        new(0x31, "Rocky Wrench", "Rocky Wrench"),
        new(0x21, "Bob-omb", "Bob-omb"),
        new(0x03, "Donut Block", "Donut-Block"),
        new(0x08, "POW Block", "POW-Block"),
        new(0x05, "Cloud Block", "Wolkenblock"),

        new(0x28, "Burner", "Brenner"),
        new(0x3B, "Cannon", "Kanone"),
        new(0x0F, "Bridge", "Brücke"),
        new(0x3C, "Mystery Mushroom / style power-up", "Mystery-Pilz / Stil-Power-up"),
        new(0x35, "Spike Top", "Spike Top"),
        new(0x34, "Boo", "Buu Huu"),
        new(0x2C, "Dry Bones", "Knochentrocken"),
        new(0x2B, "Magikoopa", "Magikoopa"),
        new(0x06, "Hidden Block", "Versteckter Block"),
        new(0x07, "Vine", "Ranke"),
        new(0x16, "P Switch", "P-Schalter"),
        new(0x13, "Door", "Tür"),

        new(0x26, "Muncher", "Muncher"),
        new(0x2A, "Wiggler", "Wiggler"),
        new(0x2F, "Goomba's Shoe / Yoshi's Egg", "Gumba-Schuh / Yoshi-Ei"),
        new(0x2E, "Koopa Clown Car", "Koopa-Clown-Kutsche"),
        new(0x11, "Mushroom Platform", "Pilzplattform"),
        new(0x3E, "Arrow Sign", "Pfeilschild"),
        new(0x39, "Track", "Schiene"),
        new(0x38, "Conveyor Belt", "Förderband"),
        new(0x40, "Grinder", "Kreissäge"),
        new(0x36, "Chain Chomp", "Kettenhund"),
        new(0x3D, "Ice Block", "Eisblock"),
        new(0x3F, "One-Way Wall", "Einbahnwand")
    ];

    public static bool IsKnown(int id) => All.Any(part => part.Id == id);
}
