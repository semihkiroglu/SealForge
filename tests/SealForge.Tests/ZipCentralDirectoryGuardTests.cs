using System.Buffers.Binary;
using System.IO.Compression;
using SealForge.Application.Services;

namespace SealForge.Tests;

public sealed class ZipCentralDirectoryGuardTests
{
    [Fact]
    public void TryValidate_AcceptsBoundedArchive()
    {
        using var stream = CreateZip(2);

        Assert.True(ZipCentralDirectoryGuard.TryValidate(stream, 2, 1024 * 1024, out var error), error);
    }

    [Fact]
    public void TryValidate_RejectsEntryCountAboveLimit()
    {
        using var stream = CreateZip(3);

        var accepted = ZipCentralDirectoryGuard.TryValidate(stream, 2, 1024 * 1024, out var error);

        Assert.False(accepted);
        Assert.Contains("entries", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryValidate_RejectsCentralDirectoryAboveSizeLimit()
    {
        using var stream = CreateZip(1);
        var length = (int)stream.Length;
        var eocdOffset = FindEocd(stream);
        var centralSizeOffset = eocdOffset + 12;
        stream.Position = centralSizeOffset;
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, 17 * 1024 * 1024);
        stream.Write(size);
        stream.Position = 0;

        var accepted = ZipCentralDirectoryGuard.TryValidate(
            stream, 20_000, 16L * 1024 * 1024, out var error);

        Assert.False(accepted);
        Assert.Contains("central directory", error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(length, stream.Length);
    }

    [Fact]
    public void TryValidate_RestoresStreamPosition()
    {
        using var stream = CreateZip(1);
        stream.Position = 7;

        _ = ZipCentralDirectoryGuard.TryValidate(stream, 20_000, 1024 * 1024, out _);

        Assert.Equal(7, stream.Position);
    }

    private static MemoryStream CreateZip(int entryCount)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index < entryCount; index++)
            {
                using var entry = archive.CreateEntry($"file-{index}.txt").Open();
                entry.WriteByte((byte)index);
            }
        }
        stream.Position = 0;
        return stream;
    }

    private static int FindEocd(Stream stream)
    {
        stream.Position = 0;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var bytes = copy.ToArray();
        for (var index = bytes.Length - 22; index >= 0; index--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(index, 4)) == 0x06054b50)
                return index;
        }

        throw new InvalidOperationException("EOCD not found.");
    }
}
