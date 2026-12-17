using System.Buffers.Binary;
using SMMDownloader.Avalonia.Services;

namespace SMMDownloader.Avalonia.Tests;

public sealed class SmmSaveFileTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "smm-save-" + Guid.NewGuid().ToString("N"));

    public SmmSaveFileTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>A save with parts 0, 1, 2 unlocked (in that order), the rest of the list free (0x7F).</summary>
    private SmmSaveFile CreateSave()
    {
        var data = new byte[0xA000];
        data.AsSpan(0x4230, 0xFF).Fill(0x7F);
        data[0x4230] = 2;
        data[0x4231] = 0;
        data[0x4232] = 1;
        data[0x4337] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x08), Crc32(data.AsSpan(0x10)));
        File.WriteAllBytes(Path.Combine(_directory, "save.dat"), data);
        return SmmSaveFile.Load(_directory, Path.Combine(_directory, "backup"));
    }

    [Fact]
    public void Parts_are_read_in_save_order()
    {
        var save = CreateSave();
        Assert.Equal([2, 0, 1], save.GetUnlockedParts());
        Assert.True(save.IsPartUnlocked(0));
        Assert.False(save.IsPartUnlocked(3));
    }

    [Fact]
    public void Locking_a_part_packs_the_list_and_unlocking_appends()
    {
        var save = CreateSave();
        save.SetPart(0, false);
        save.SetPart(40, true);
        save.Save();

        var data = File.ReadAllBytes(save.SavePath);
        Assert.Equal(new byte[] { 2, 1, 40, 0x7F }, data[0x4230..0x4234]);
        Assert.Equal(0x7F, data[0x432E]);

        var reloaded = SmmSaveFile.Load(_directory, Path.Combine(_directory, "backup"));
        Assert.Equal([2, 1, 40], reloaded.GetUnlockedParts());
    }

    [Fact]
    public void Unknown_part_ids_are_ignored_and_never_written()
    {
        var save = CreateSave();
        Assert.Throws<ArgumentOutOfRangeException>(() => save.SetPart(0x20, true));
        Assert.Equal(60, SmmSaveFile.PartCount);
        Assert.Equal(60, SMMDownloader.Avalonia.Models.EditorPart.All.Select(part => part.Id).Distinct().Count());
    }

    [Fact]
    public void Options_round_trip()
    {
        var save = CreateSave();
        Assert.True(save.GamePad3DAudio);
        Assert.False(save.JumpDashControls);
        save.JumpDashControls = true;
        save.NotifyMyCourses = true;
        save.Save();

        var reloaded = SmmSaveFile.Load(_directory, Path.Combine(_directory, "backup"));
        Assert.True(reloaded.JumpDashControls);
        Assert.True(reloaded.NotifyMyCourses);
        Assert.False(reloaded.NotifyOtherCreators);
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var k = 0; k < 8; k++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }
}
