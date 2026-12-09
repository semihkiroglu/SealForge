using System.Buffers.Binary;
using System.IO.Compression;

namespace SealForge.Application.Services;

/// <summary>
/// Bounds a ZIP's central directory before <see cref="ZipArchive.Entries"/> is
/// touched. ZipArchive materializes every central-directory entry on first
/// access, so an attacker-controlled entry count or directory size must be
/// rejected from the EOCD record first.
/// </summary>
public static class ZipCentralDirectoryGuard
{
    // The non-ZIP64 end-of-central-directory record stores the entry count as
    // a 16-bit value, so 65,534 is the largest archive this guard can count
    // without accepting ZIP64. Keep it equal to the NUPKG hard ceiling.
    public const int DefaultMaxEntries = 65_534;
    public const long DefaultMaxCentralDirectoryBytes = 64L * 1024 * 1024;

    private const uint EndOfCentralDirectorySignature = 0x06054b50;
    private const int EndOfCentralDirectorySize = 22;
    private const int MaxCommentLength = 65_535;

    public static bool TryValidate(
        Stream stream,
        int maxEntries,
        long maxCentralDirectoryBytes,
        out string? error)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maxEntries < 1)
            throw new ArgumentOutOfRangeException(nameof(maxEntries));
        if (maxCentralDirectoryBytes < 1)
            throw new ArgumentOutOfRangeException(nameof(maxCentralDirectoryBytes));

        error = null;
        if (!stream.CanSeek)
        {
            error = "The ZIP archive is not seekable.";
            return false;
        }

        var originalPosition = stream.Position;
        try
        {
            var length = stream.Length;
            if (length < EndOfCentralDirectorySize)
            {
                error = "The ZIP archive is too short.";
                return false;
            }

            var tailLength = (int)Math.Min(length, EndOfCentralDirectorySize + MaxCommentLength);
            var tail = new byte[tailLength];
            stream.Position = length - tailLength;
            stream.ReadExactly(tail);

            var eocdOffset = FindEndOfCentralDirectory(tail);
            if (eocdOffset < 0 || eocdOffset + EndOfCentralDirectorySize > tail.Length)
            {
                error = "The ZIP end-of-central-directory record is missing.";
                return false;
            }

            var eocd = tail.AsSpan(eocdOffset, EndOfCentralDirectorySize);
            var entryCount = BinaryPrimitives.ReadUInt16LittleEndian(eocd[10..12]);
            var directorySize = BinaryPrimitives.ReadUInt32LittleEndian(eocd[12..16]);
            var directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(eocd[16..20]);

            if (entryCount == ushort.MaxValue ||
                directorySize == uint.MaxValue ||
                directoryOffset == uint.MaxValue)
            {
                error = "The ZIP64 central directory is not accepted.";
                return false;
            }

            if (entryCount > maxEntries)
            {
                error = $"The ZIP archive contains {entryCount} entries; the limit is {maxEntries}.";
                return false;
            }

            if (directorySize > maxCentralDirectoryBytes)
            {
                error = "The ZIP central directory exceeds the size limit.";
                return false;
            }

            var eocdAbsoluteOffset = length - tailLength + eocdOffset;
            if ((long)directoryOffset + directorySize > eocdAbsoluteOffset)
            {
                error = "The ZIP central directory has an invalid range.";
                return false;
            }

            return true;
        }
        catch (EndOfStreamException)
        {
            error = "The ZIP end-of-central-directory record is truncated.";
            return false;
        }
        finally
        {
            stream.Position = originalPosition;
        }
    }

    private static int FindEndOfCentralDirectory(ReadOnlySpan<byte> tail)
    {
        for (var index = tail.Length - EndOfCentralDirectorySize; index >= 0; index--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail[index..(index + 4)]) ==
                EndOfCentralDirectorySignature)
            {
                return index;
            }
        }

        return -1;
    }
}
