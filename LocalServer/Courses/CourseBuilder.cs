using System.Buffers.Binary;

namespace SMMDownloader.LocalServer.Courses;

/// <summary>Raw TNL thumbnails (51200 bytes each, uncompressed): the wide course strip and the 320x240 picture.</summary>
public sealed record CourseThumbnails(byte[] Strip, byte[] Thumbnail);

/// <summary>
/// Builds a course file from the database's main course data when no original file is at hand:
/// the main area comes from the API unchanged, the sub area is rebuilt empty (only for courses whose
/// pipes do not lead into a sub area) and the thumbnails come from the app.
/// </summary>
public static class CourseBuilder
{
    /// <summary>Decodes the API's compressed main course data; null when it is missing or broken.</summary>
    public static byte[]? DecodeMain(byte[]? mainAsh)
    {
        if (mainAsh == null) return null;
        try
        {
            var main = Ash0.Decode(mainAsh, 0, CoursePackage.CdtSize, out _);
            return main[7] == 0x0B && BinaryPrimitives.ReadUInt32BigEndian(main.AsSpan(8)) == Crc32.Compute(main.AsSpan(0x10)) ? main : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a pipe of the main area leads into the sub area (pipe flag bits 20-23, found on every scanned
    /// course with a used sub area and on none without). The database has no sub area data for those.
    /// </summary>
    public static bool UsesSubArea(byte[] main)
    {
        var count = Math.Min(BinaryPrimitives.ReadUInt32BigEndian(main.AsSpan(0xEC)), 2600u);
        for (var i = 0; i < count; i++)
        {
            var o = main.AsSpan(0xF0 + i * 0x20, 0x20);
            if (o[0x18] == 9 && (BinaryPrimitives.ReadUInt32BigEndian(o[0x0C..]) & 0x00F00000) != 0) return true;
        }
        return false;
    }

    /// <summary>An empty sub area matching the main area's header (verified against 151 original files).</summary>
    public static byte[] EmptySubArea(byte[] main)
    {
        var sub = new byte[CoursePackage.CdtSize];
        main.AsSpan(0, 0xF0).CopyTo(sub);
        sub[0x72] = 0;
        sub[0x73] = 1;
        sub.AsSpan(0x74, 4).Clear();
        sub.AsSpan(0xEC, 4).Clear();
        for (var i = 0; i < 300; i++)
        {
            var effect = sub.AsSpan(0x145F0 + i * 8, 8);
            effect[0] = effect[1] = effect[3] = effect[4] = 0xFF;
        }
        BinaryPrimitives.WriteUInt32BigEndian(sub.AsSpan(8), Crc32.Compute(sub.AsSpan(0x10)));
        return sub;
    }

    /// <summary>Wraps a baseline JPEG as a TNL file; null when it does not fit.</summary>
    public static byte[]? WrapTnl(byte[] jpeg)
    {
        if (jpeg.Length > CoursePackage.TnlSize - 8) return null;
        var tnl = new byte[CoursePackage.TnlSize];
        BinaryPrimitives.WriteUInt32BigEndian(tnl.AsSpan(4), (uint)jpeg.Length);
        jpeg.CopyTo(tnl, 8);
        BinaryPrimitives.WriteUInt32BigEndian(tnl, Crc32.Compute(tnl.AsSpan(4)));
        return tnl;
    }

    /// <summary>
    /// The course file: strip, main and sub area (as the database stores them; an empty sub area when it has
    /// none), thumbnail; checked like a downloaded one.
    /// </summary>
    public static byte[] Build(byte[] mainAsh, byte[] main, CourseThumbnails thumbnails, byte[]? subAsh = null)
    {
        using var file = new MemoryStream();
        file.Write(Ash0Encoder.Encode(thumbnails.Strip));
        var mainEnd = Ash0.Decode(mainAsh, 0, CoursePackage.CdtSize, out var end) is not null ? end : 0;
        file.Write(mainAsh.AsSpan(0, mainEnd));
        if (subAsh != null)
        {
            Ash0.Decode(subAsh, 0, CoursePackage.CdtSize, out var subEnd);
            file.Write(subAsh.AsSpan(0, subEnd));
        }
        else
        {
            file.Write(Ash0Encoder.Encode(EmptySubArea(main)));
        }
        file.Write(Ash0Encoder.Encode(thumbnails.Thumbnail));
        var bytes = file.ToArray();
        CoursePackage.Parse(bytes);
        return bytes;
    }
}
