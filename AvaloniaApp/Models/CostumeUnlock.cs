using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SMMDownloader.Avalonia.Models;

/// <summary>One unlock checkbox in the Save Editor: a Mystery Mushroom costume or an editor part.</summary>
public sealed class CostumeUnlock : INotifyPropertyChanged
{
    private bool _isUnlocked;

    public int Bit { get; init; }
    public int Number => Bit + 1;
    public string Name { get; init; } = "";
    public string? LabelText { get; init; }
    public string Label => LabelText ?? $"#{Number:000}  {Name}";

    public bool IsUnlocked
    {
        get => _isUnlocked;
        set
        {
            if (_isUnlocked == value)
            {
                return;
            }

            _isUnlocked = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    /// <summary>
    /// Costume names in the game's numbering (#1..#153, per the Super Mario Wiki costume table).
    /// Assumption: costume #N is bit N-1 of the unlock bitfield, lowest bit first.
    /// </summary>
    public static readonly string[] Names =
    [
        "Mystery Mushroom", "Mario", "Peach", "Luigi", "Bowser", "Goomba", "? Block", "Trampoline", "Toad",
        "Bowser Jr.", "Mario (Silver)", "Mario (Gold)", "Builder Mario", "Yoshi", "Shy Guy", "Wario", "Rosalina",
        "Sidestepper", "Shellcreeper", "Mario (Mario Bros.)", "Dr. Mario", "Kart Mario", "Waluigi",
        "Green Yarn Yoshi", "Pink Yarn Yoshi", "Light-Blue Yarn Yoshi", "Mega Yarn Yoshi", "Donkey Kong Jr.",
        "Donkey Kong", "Diddy Kong", "Kirby", "King Dedede", "Meta Knight", "Pit", "Palutena", "Dark Pit",
        "Mega Man", "Samus", "Zero Suit Samus", "R.O.B.", "Marth", "Ike", "Lucina", "Robin", "Pikachu",
        "Charizard", "Jigglypuff", "Mewtwo", "Lucario", "Greninja", "Captain Olimar", "Pikmin", "Link", "Zelda",
        "Ganondorf", "Sheik", "Tingle", "Toon Link", "Shulk", "Ness", "Lucas", "Inkling Squid", "Inkling Boy",
        "Inkling Girl", "Wii Balance Board", "Wii Fit Trainer", "Chibi-Robo", "Villager", "Tom Nook",
        "K.K. Slider", "Resetti", "Rover", "Timmy & Tommy", "Blathers", "Mabel", "Kapp'n", "Celeste", "Kicks",
        "Isabelle (Summer Outfit)", "Isabelle (Winter Outfit)", "Digby", "Cyrus", "Reese", "Lottie",
        "Captain Falcon", "Mr. Game & Watch", "Sonic", "Duck Hunt", "PAC-MAN", "Foreman Spike", "Little Mac",
        "Fox McCloud", "Falco Lombardi", "Slippy Toad", "Peppy Hare", "Arwing", "Mahjong Tile", "Dr. Lobe",
        "Ashley", "Nikki", "Fighter Fly", "Totem Link", "Arino KACHO", "SUPER MARIO KUN", "Cat Mario",
        "Cat Peach", "Necky", "Frog Mario", "Mario Trio", "GLA", "Felyne", "Sky Pop", "Arcade Bunny",
        "Master Belch", "Mr. Saturn", "Captain Toad", "Bike", "Birdo", "Yamamura", "Daisy",
        "Professor E. Gadd", "Bulbasaur", "Charmander", "Squirtle", "Chitoge Kirisaki", "Barbara the Bat",
        "Statue Mario", "Mary O.", "Toadette", "Yu Ayasaki", "Starfy", "Wolf Link", "Balloon Fighter", "Nabbit",
        "Tetra", "Donbe", "Hikari", "Ayumi Tachibana", "Baby Mario", "Iris Archwell", "Mallo", "Bubbles",
        "Diskun", "Volleyball Player", "BABYMETAL", "Popo & Nana", "Kitty White", "Melody", "Shaun the Sheep",
        "Undodog", "Dr. Kawashima", "Callie", "Marie"
    ];
}
