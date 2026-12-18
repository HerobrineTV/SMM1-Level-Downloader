using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;

namespace SMMDownloader.LocalServer.Courses;

/// <summary>A player profile as the game sees it: the Mii meta binary plus the name the game shows.</summary>
public sealed record MiiProfile(ulong Pid, ulong DataId, string Nnid, byte[] MetaBinary, string Country);

/// <summary>
/// The Miis of course makers, world record holders and first clearers. The level API sends them as
/// base64 of the original 140 byte "BPFC" meta binary; players without a Mii get a renamed copy of a known one.
/// </summary>
public sealed class MiiStore
{
    public const int MetaSize = 140;
    private const int MiiOffset = 24;
    private const int MiiSize = 96;
    private const ulong FirstDataId = 400_000_000;

    private readonly ConcurrentDictionary<ulong, MiiProfile> _byPid = new();
    private readonly ConcurrentDictionary<ulong, MiiProfile> _byDataId = new();
    private readonly object _gate = new();
    private ulong _nextDataId = FirstDataId;
    private byte[]? _template;

    /// <summary>Remembers the Mii of a player from the API; returns false if the data is not a Mii meta binary.</summary>
    public bool Register(long pid, string? nnid, string? base64, string? country)
    {
        if (pid <= 0 || string.IsNullOrEmpty(base64)) return false;
        byte[] meta;
        try { meta = Convert.FromBase64String(base64); }
        catch (FormatException) { return false; }
        if (!IsMiiMeta(meta)) return false;

        lock (_gate)
        {
            _template ??= meta;
            var existing = _byPid.GetValueOrDefault((ulong)pid);
            var profile = new MiiProfile((ulong)pid, existing?.DataId ?? _nextDataId++, nnid ?? existing?.Nnid ?? "", meta,
                country ?? existing?.Country ?? "");
            _byPid[profile.Pid] = profile;
            _byDataId[profile.DataId] = profile;
        }
        return true;
    }

    public MiiProfile? ByDataId(ulong dataId) => _byDataId.GetValueOrDefault(dataId);

    /// <summary>The Mii of <paramref name="pid"/>; unknown players get a copy of a known Mii named <paramref name="name"/>.</summary>
    public MiiProfile? ByPid(ulong pid, string? name = null)
    {
        if (_byPid.TryGetValue(pid, out var known)) return known;
        lock (_gate)
        {
            if (_byPid.TryGetValue(pid, out known)) return known;
            if (_template == null) return null;
            var label = string.IsNullOrWhiteSpace(name) ? "Player" : name;
            var profile = new MiiProfile(pid, _nextDataId++, label, Rename(_template, label), "");
            _byPid[pid] = profile;
            _byDataId[profile.DataId] = profile;
            return profile;
        }
    }

    public static bool IsMiiMeta(byte[] meta) =>
        meta.Length == MetaSize && meta[0] == 'B' && meta[1] == 'P' && meta[2] == 'F' && meta[3] == 'C' &&
        MiiCrc(meta.AsSpan(MiiOffset, MiiSize - 2)) == BinaryPrimitives.ReadUInt16BigEndian(meta.AsSpan(MiiOffset + MiiSize - 2));

    /// <summary>Copies a Mii meta binary with a new Mii name (UTF-16LE at 0x1A, 10 characters) and a fixed checksum.</summary>
    public static byte[] Rename(byte[] meta, string name)
    {
        var copy = (byte[])meta.Clone();
        var mii = copy.AsSpan(MiiOffset, MiiSize);
        var clean = new string(name.Where(c => c >= ' ' && c != '%' && c != '\\').Take(10).ToArray());
        var nameField = mii.Slice(0x1A, 20);
        nameField.Clear();
        Encoding.Unicode.GetBytes(clean, nameField);
        BinaryPrimitives.WriteUInt16BigEndian(mii.Slice(MiiSize - 2), MiiCrc(mii[..(MiiSize - 2)]));
        return copy;
    }

    /// <summary>CRC-16/XMODEM over the data followed by two zero bytes, as the Mii format stores it.</summary>
    private static ushort MiiCrc(ReadOnlySpan<byte> data)
    {
        var hash = 0;
        void Feed(byte value)
        {
            for (var i = 0; i < 8; i++)
            {
                var flag = hash & 0x8000;
                hash = (hash << 1) & 0xFFFF;
                if (flag != 0) hash ^= 0x1021;
            }
            hash ^= value;
        }
        foreach (var b in data) Feed(b);
        Feed(0);
        Feed(0);
        return (ushort)hash;
    }
}
