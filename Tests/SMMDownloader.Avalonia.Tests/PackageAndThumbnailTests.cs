using System.Buffers.Binary;
using System.Reflection;
using SMMDownloader.Avalonia.Services;
using SMMDownloader.Avalonia.Services.Thumbnails;

namespace SMMDownloader.Avalonia.Tests;

public class PackageAndThumbnailTests
{
    public PackageAndThumbnailTests() => SyntheticCourse.EnsureAvalonia();

    [Fact]
    public void ValidArchiveYieldsExactFourMemberPackage()
    {
        var members = SyntheticCourse.Members();
        var raw = SyntheticCourse.Package(members);

        var package = Smm1CoursePackage.Validate(raw);

        Assert.Equal(4, package.Members.Count);
        Assert.Equal(CourseRoles.TotalMemberBytes, package.Members.Sum(member => member.Length));
        Assert.Equal([51200, 86016, 86016, 51200], package.Members.Select(member => member.Length));
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(members[i], package.Members[i].CopyBytes());
        }

        Assert.Equal(raw.Length, package.Members[3].FrameEnd);
        Assert.Equal(raw, package.CopyRaw());
        Assert.True(package.VerifyRawIntegrity());
    }

    [Fact]
    public void ValidatedPackageIsDefensivelyCopied()
    {
        var raw = SyntheticCourse.Package();
        var package = Smm1CoursePackage.Validate(raw);
        var hash = package.RawSha256;

        raw[100] ^= 0xFF;
        var copy = package.CopyRaw();
        copy[100] ^= 0xFF;
        package.Members[1].CopyBytes()[50] ^= 0xFF;

        Assert.True(package.VerifyRawIntegrity());
        Assert.Equal(hash, package.RawSha256);
        Assert.Equal(SyntheticCourse.Members()[1], package.Members[1].CopyBytes());
    }

    [Fact]
    public void StandardThumbnailAndStripDecodeToExpectedSizes()
    {
        var package = Smm1CoursePackage.Validate(SyntheticCourse.Package());

        using var thumbnail = TnlThumbnail.Decode(CourseRole.Thumbnail, package[CourseRole.Thumbnail].Span, out var thumbnailStatus);
        using var strip = TnlThumbnail.Decode(CourseRole.Strip, package[CourseRole.Strip].Span, out var stripStatus);

        Assert.Equal(TnlStatus.Valid, thumbnailStatus);
        Assert.Equal(TnlStatus.Valid, stripStatus);
        Assert.Equal(new global::Avalonia.PixelSize(320, 240), thumbnail!.PixelSize);
        Assert.Equal(new global::Avalonia.PixelSize(720, 81), strip!.PixelSize);
    }

    [Fact]
    public void InvalidTnlCrcIsRejected()
    {
        var tnl = SyntheticCourse.Tnl(SyntheticCourse.Jpeg(320, 240, SkiaSharp.SKColors.Green));
        tnl[51199] ^= 0x01; // padding beyond the JPEG is covered by the checksum too

        Assert.Equal(TnlStatus.ChecksumMismatch, TnlThumbnail.Check(CourseRole.Thumbnail, tnl).Status);
        Assert.Null(TnlThumbnail.Decode(CourseRole.Thumbnail, tnl, out _));
    }

    [Fact]
    public void InvalidDeclaredJpegSliceIsRejected()
    {
        var jpeg = SyntheticCourse.Jpeg(320, 240, SkiaSharp.SKColors.Green);
        var shortened = SyntheticCourse.Tnl(jpeg);
        BinaryPrimitives.WriteUInt32BigEndian(shortened.AsSpan(4), (uint)jpeg.Length - 10);
        SyntheticCourse.SealTnl(shortened);

        var oversized = SyntheticCourse.Tnl(jpeg);
        BinaryPrimitives.WriteUInt32BigEndian(oversized.AsSpan(4), 51193);
        SyntheticCourse.SealTnl(oversized);

        Assert.Equal(TnlStatus.InvalidWrapper, TnlThumbnail.Check(CourseRole.Thumbnail, shortened).Status);
        Assert.Equal(TnlStatus.InvalidWrapper, TnlThumbnail.Check(CourseRole.Thumbnail, oversized).Status);
    }

    [Fact]
    public void ConcealedDataAfterEarlyEoiIsRejected()
    {
        var jpeg = SyntheticCourse.Jpeg(320, 240, SkiaSharp.SKColors.Green).ToList();
        jpeg.InsertRange(jpeg.Count - 2, [0xFF, 0xD9, 0x41, 0x42]);
        var tnl = SyntheticCourse.Tnl(jpeg.ToArray());

        Assert.Equal(TnlStatus.InvalidJpeg, TnlThumbnail.Check(CourseRole.Thumbnail, tnl).Status);
    }

    [Theory]
    [InlineData(CourseRole.Thumbnail, 2000, 2000)] // beyond 1,024 axis and 1,048,576 pixel caps
    [InlineData(CourseRole.Thumbnail, 640, 480)]   // within caps, wrong representation
    [InlineData(CourseRole.Strip, 800, 81)]        // strip wider than 720
    [InlineData(CourseRole.Strip, 720, 82)]
    public void UnexpectedDimensionsAreRejectedBeforePixelAllocation(CourseRole role, int width, int height)
    {
        var tnl = SyntheticCourse.Tnl(SyntheticCourse.Jpeg(64, 48, SkiaSharp.SKColors.Green));
        PatchSof0(tnl, width, height);

        Assert.Equal(TnlStatus.UnexpectedDimensions, TnlThumbnail.Check(role, tnl).Status);
        Assert.Null(TnlThumbnail.Decode(role, tnl, out _));
    }

    [Fact]
    public void OneMalformedThumbnailKeepsTheOtherAndThePackage()
    {
        var members = SyntheticCourse.Members();
        members[0][9] = 0x00; // strip no longer starts with SOI
        SyntheticCourse.SealTnl(members[0]);

        var package = Smm1CoursePackage.Validate(SyntheticCourse.Package(members));
        var strip = TnlThumbnail.Decode(CourseRole.Strip, package[CourseRole.Strip].Span, out var stripStatus);
        using var thumbnail = TnlThumbnail.Decode(CourseRole.Thumbnail, package[CourseRole.Thumbnail].Span, out var thumbnailStatus);

        Assert.Null(strip);
        Assert.Equal(TnlStatus.InvalidWrapper, stripStatus);
        Assert.Equal(TnlStatus.Valid, thumbnailStatus);
        Assert.NotNull(thumbnail);
    }

    [Fact]
    public void CorruptCdtChecksumRejectsPackage()
    {
        var members = SyntheticCourse.Members();
        members[1][0x2000] ^= 0x10;

        var error = Assert.Throws<PackageFormatException>(() => Smm1CoursePackage.Validate(SyntheticCourse.Package(members)));
        Assert.Equal(PackageStatus.ChecksumMismatch, error.Status);
    }

    [Fact]
    public void TruncatedTrailingAndMissingMembersFailClosed()
    {
        var raw = SyntheticCourse.Package();
        var three = SyntheticCourse.Members().Take(3).SelectMany(SyntheticCourse.Ash).ToArray();

        Assert.Throws<PackageFormatException>(() => Smm1CoursePackage.Validate(raw.AsSpan(0, raw.Length - 4)));
        Assert.Equal(PackageStatus.InvalidBoundary,
            Assert.Throws<PackageFormatException>(() => Smm1CoursePackage.Validate([.. raw, 0, 0, 0, 0])).Status);
        Assert.Equal(PackageStatus.MemberCount,
            Assert.Throws<PackageFormatException>(() => Smm1CoursePackage.Validate([.. raw, .. SyntheticCourse.Ash(new byte[51200])])).Status);
        Assert.Equal(PackageStatus.MemberCount,
            Assert.Throws<PackageFormatException>(() => Smm1CoursePackage.Validate(three)).Status);
    }

    [Fact]
    public void WrongRoleSizeAndOversizeInputAreRejected()
    {
        var members = SyntheticCourse.Members();
        var wrongOrder = SyntheticCourse.Package([members[1], members[0], members[2], members[3]]);

        Assert.Equal(PackageStatus.SizeMismatch,
            Assert.Throws<PackageFormatException>(() => Smm1CoursePackage.Validate(wrongOrder)).Status);
        Assert.Equal(PackageStatus.TooLarge,
            Assert.Throws<PackageFormatException>(() => Smm1CoursePackage.Validate(new byte[Smm1CoursePackage.MaxInputBytes + 1])).Status);
    }

    [Fact]
    public void ExistingDownloadSplitterFindsTheValidatedMembers()
    {
        // The cached download writes the raw capture and runs the normal splitter/extractor;
        // both must agree with the strict validator for the published files to verify.
        var raw = SyntheticCourse.Package();
        var package = Smm1CoursePackage.Validate(raw);
        var find = typeof(LevelDownloadService).GetMethod("FindAshParts", BindingFlags.NonPublic | BindingFlags.Static)!;
        var starts = ((IEnumerable<int>)find.Invoke(null, [raw])!).ToList();

        Assert.Equal(package.Members.Select(member => member.FrameStart), starts);
        for (var i = 0; i < 4; i++)
        {
            var end = i + 1 < starts.Count ? starts[i + 1] : raw.Length;
            Assert.Equal(package.Members[i].CopyBytes(), AshExtractor.Decompress(raw[starts[i]..end]));
        }
    }

    [Fact]
    public void LocalRealPackagesValidateWhenAvailable()
    {
        foreach (var file in LocalFixtures.OfficialPackages())
        {
            var package = Smm1CoursePackage.Validate(File.ReadAllBytes(file));
            Assert.True(TnlThumbnail.Check(CourseRole.Thumbnail, package[CourseRole.Thumbnail].Span).IsValid, file);
            Assert.True(TnlThumbnail.Check(CourseRole.Strip, package[CourseRole.Strip].Span).IsValid, file);
            using var image = TnlThumbnail.Decode(CourseRole.Thumbnail, package[CourseRole.Thumbnail].Span, out _);
            Assert.NotNull(image);
        }
    }

    private static void PatchSof0(byte[] tnl, int width, int height)
    {
        var length = (int)BinaryPrimitives.ReadUInt32BigEndian(tnl.AsSpan(4));
        for (var i = 10; i < 8 + length - 9; i++)
        {
            if (tnl[i] == 0xFF && tnl[i + 1] == 0xC0)
            {
                BinaryPrimitives.WriteUInt16BigEndian(tnl.AsSpan(i + 5), (ushort)height);
                BinaryPrimitives.WriteUInt16BigEndian(tnl.AsSpan(i + 7), (ushort)width);
                SyntheticCourse.SealTnl(tnl);
                return;
            }
        }

        throw new InvalidOperationException("No SOF0 marker in the synthetic JPEG.");
    }
}
