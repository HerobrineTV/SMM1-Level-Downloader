using System.Buffers.Binary;
using SMMDownloader.Avalonia.Models;

namespace SMMDownloader.Avalonia.Services;

/// <summary>
/// Super Mario Maker (Wii U) save.dat as Cemu stores it: unencrypted, 0xA000 bytes.
/// - 0x08: CRC32 (zlib) of bytes 0x10..end, big endian (same scheme as course_data.cdt).
/// - 0x4230: editor parts that are unlocked, one part id per byte in palette order, 0x7F = free entry.
/// - 0x4332..0x4339: options (control scheme, GamePad 3D audio, notifications).
/// - 0x4340: Coursebot table, one byte per courseNNN folder (0..119) = its Coursebot position, 0xFF = not shown.
/// - 0x85E0: 0x14 bytes of Mystery Mushroom costume unlock bits (0xFF = all unlocked).
/// Coursebot and costume offsets match the MIT cemu-smm library; the parts list and options follow
/// kinnay's Nintendo-File-Formats notes. All were checked against a real save.
/// Every write first copies the original save.dat into the backup folder (once per loaded file).
/// </summary>
public sealed class SmmSaveFile
{
    public const int SlotCount = 120;
    public const byte EmptyPosition = 0xFF;
    private const int SaveSize = 0xA000;
    private const int CrcOffset = 0x08;
    private const int CrcStart = 0x10;
    private const int OrderOffset = 0x4340;
    private const int CostumeOffset = 0x85E0;
    private const int CostumeLength = 0x14;
    private const int PartsOffset = 0x4230;
    private const int PartsLength = 0xFF;
    private const byte EmptyPart = 0x7F;
    private const int ControlSchemeOffset = 0x4332;
    private const int GamePad3DAudioOffset = 0x4337;
    private const int NotifyOtherCreatorsOffset = 0x4338;
    private const int NotifyMyCoursesOffset = 0x4339;

    /// <summary>Number of real editor parts (see <see cref="EditorPart.All"/>); a fully unlocked save lists all of them.</summary>
    public static int PartCount => EditorPart.All.Count;

    private readonly byte[] _data;
    private readonly string _backupDirectory;
    private bool _backupDone;

    private SmmSaveFile(string profilePath, byte[] data, string backupDirectory)
    {
        ProfilePath = profilePath;
        _data = data;
        _backupDirectory = backupDirectory;
    }

    public string ProfilePath { get; }
    public string SavePath => Path.Combine(ProfilePath, "save.dat");
    public string? LastBackupPath { get; private set; }

    public static SmmSaveFile Load(string profilePath, string backupDirectory)
    {
        var path = Path.Combine(profilePath, "save.dat");
        var data = File.ReadAllBytes(path);
        if (data.Length != SaveSize)
        {
            throw new InvalidDataException($"save.dat has an unexpected size ({data.Length} bytes).");
        }

        if (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(CrcOffset)) != ComputeCrc(data))
        {
            throw new InvalidDataException("save.dat checksum does not match; the file is not edited to be safe.");
        }

        return new SmmSaveFile(profilePath, data, backupDirectory);
    }

    /// <summary>Coursebot position of a courseNNN folder, or null when it isn't shown.</summary>
    public int? GetPosition(int folderIndex)
    {
        var value = _data[OrderOffset + folderIndex];
        return value == EmptyPosition ? null : value;
    }

    /// <summary>Folder index shown at a Coursebot position, or null when that position is empty.</summary>
    public int? GetFolderAt(int position)
    {
        for (var folder = 0; folder < SlotCount; folder++)
        {
            if (_data[OrderOffset + folder] == position)
            {
                return folder;
            }
        }

        return null;
    }

    /// <summary>Puts a folder on a Coursebot position; a course already there swaps to the folder's old position.</summary>
    public void MoveToPosition(int folderIndex, int position)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(folderIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(folderIndex, SlotCount);
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(position, SlotCount);

        var oldPosition = _data[OrderOffset + folderIndex];
        var occupant = GetFolderAt(position);
        if (occupant is { } other && other != folderIndex)
        {
            _data[OrderOffset + other] = oldPosition;
        }

        _data[OrderOffset + folderIndex] = (byte)position;
    }

    /// <summary>Hides a folder from the Coursebot without deleting its files.</summary>
    public void RemoveFromCoursebot(int folderIndex) => _data[OrderOffset + folderIndex] = EmptyPosition;

    /// <summary>Number of unlocked Mystery Mushroom costume bits (of 160).</summary>
    public int UnlockedCostumeBits =>
        _data.AsSpan(CostumeOffset, CostumeLength).ToArray().Sum(value => System.Numerics.BitOperations.PopCount(value));

    public static int CostumeBitCount => CostumeLength * 8;

    public bool IsCostumeUnlocked(int bit) => (_data[CostumeOffset + (bit / 8)] & (1 << (bit % 8))) != 0;

    public void SetCostume(int bit, bool unlocked)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bit);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(bit, CostumeBitCount);
        if (unlocked)
        {
            _data[CostumeOffset + (bit / 8)] |= (byte)(1 << (bit % 8));
        }
        else
        {
            _data[CostumeOffset + (bit / 8)] &= (byte)~(1 << (bit % 8));
        }
    }

    /// <summary>Unlocked editor part ids in the order the save lists them.</summary>
    public IReadOnlyList<int> GetUnlockedParts()
    {
        var parts = new List<int>();
        foreach (var value in _data.AsSpan(PartsOffset, PartsLength))
        {
            if (EditorPart.IsKnown(value) && !parts.Contains(value))
            {
                parts.Add(value);
            }
        }

        return parts;
    }

    public bool IsPartUnlocked(int part) => GetUnlockedParts().Contains(part);

    /// <summary>
    /// Unlocking appends the part to the list; locking removes it and moves the following entries up,
    /// so the list stays packed like the game writes it.
    /// </summary>
    public void SetPart(int part, bool unlocked)
    {
        if (!EditorPart.IsKnown(part))
        {
            // Unknown ids can crash the game (0x20 and 0x22 do), so never write them.
            throw new ArgumentOutOfRangeException(nameof(part), part, "Not a known editor part id.");
        }

        var parts = GetUnlockedParts().ToList();
        if (unlocked == parts.Contains(part))
        {
            return;
        }

        if (unlocked)
        {
            parts.Add(part);
        }
        else
        {
            parts.Remove(part);
        }

        var span = _data.AsSpan(PartsOffset, PartsLength);
        span.Fill(EmptyPart);
        for (var i = 0; i < parts.Count; i++)
        {
            span[i] = (byte)parts[i];
        }
    }

    /// <summary>false = Dash/Jump (default), true = Jump/Dash.</summary>
    public bool JumpDashControls
    {
        get => _data[ControlSchemeOffset] != 0;
        set => _data[ControlSchemeOffset] = value ? (byte)1 : (byte)0;
    }

    public bool GamePad3DAudio
    {
        get => _data[GamePad3DAudioOffset] != 0;
        set => _data[GamePad3DAudioOffset] = value ? (byte)1 : (byte)0;
    }

    public bool NotifyOtherCreators
    {
        get => _data[NotifyOtherCreatorsOffset] != 0;
        set => _data[NotifyOtherCreatorsOffset] = value ? (byte)1 : (byte)0;
    }

    public bool NotifyMyCourses
    {
        get => _data[NotifyMyCoursesOffset] != 0;
        set => _data[NotifyMyCoursesOffset] = value ? (byte)1 : (byte)0;
    }

    /// <summary>The whole file as it would be written (checksum fixed); used for uploading.</summary>
    public byte[] GetBytes() => File.ReadAllBytes(SavePath);
    public void SetAllCostumes(bool unlocked) =>
        _data.AsSpan(CostumeOffset, CostumeLength).Fill(unlocked ? (byte)0xFF : (byte)0x00);

    /// <summary>Backs up the original file (first write only), fixes the checksum and writes save.dat.</summary>
    public void Save()
    {
        if (!_backupDone)
        {
            Directory.CreateDirectory(_backupDirectory);
            LastBackupPath = Path.Combine(_backupDirectory, $"save_{DateTime.Now:yyyyMMdd_HHmmss_fff}.dat");
            File.Copy(SavePath, LastBackupPath, overwrite: false);
            _backupDone = true;
        }

        BinaryPrimitives.WriteUInt32BigEndian(_data.AsSpan(CrcOffset), ComputeCrc(_data));
        var temp = SavePath + ".tmp";
        File.WriteAllBytes(temp, _data);
        File.Move(temp, SavePath, overwrite: true);
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Standard CRC32 (zlib, reflected 0xEDB88320) of bytes 0x10..end.</summary>
    private static uint ComputeCrc(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data.AsSpan(CrcStart))
        {
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var i = 0u; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[i] = c;
        }

        return table;
    }
}
