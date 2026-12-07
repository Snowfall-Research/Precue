using System.Buffers.Binary;
using System.IO.Compression;

namespace Precue;

internal static class ZipScanner
{
    private const int MaxEntries = 4096;
    private const int MaxDirectoryBytes = 4 * 1024 * 1024;
    private const int EndRecordSize = 22;
    private const int Zip64LocatorSize = 20;
    private const int Zip64EndRecordSize = 56;

    internal static ScanResult Scan(FileStream file)
    {
        if (!HasBoundedDirectory(file))
        {
            return ScanResult.Incomplete(
                "The ZIP is malformed, uses an unsupported layout, or exceeds the directory limits.");
        }

        file.Position = 0;
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > MaxEntries)
            return ScanResult.Incomplete("The ZIP exceeds the 4,096-entry limit.");

        long unpackedBudget = InputScanner.MaxInputBytes;
        long packedBudget = InputScanner.MaxInputBytes;
        int inspected = 0;
        int incomplete = 0;
        int nestedSkipped = 0;
        int overflowIndicators = 0;
        int bitmapInconsistencies = 0;
        string? firstOverflow = null;
        string? firstInconsistency = null;
        string? firstIssue = null;
        foreach (var entry in archive.Entries)
        {
            InputKind kind = InputScanner.KindOf(entry.FullName);
            if (kind == InputKind.Archive)
            {
                nestedSkipped++;
                continue;
            }
            if (kind == InputKind.Unsupported)
                continue;

            ScanResult result;
            if (entry.IsEncrypted)
            {
                result = ScanResult.Incomplete("The file is encrypted.");
            }
            else if (entry.Length < 0 || entry.CompressedLength < 0)
            {
                result = ScanResult.Incomplete("The file has an invalid ZIP entry size.");
            }
            else if (entry.Length > unpackedBudget || entry.CompressedLength > packedBudget)
            {
                result = ScanResult.Incomplete("The 4 GiB archive scan budget would be exceeded.");
            }
            else
            {
                unpackedBudget -= entry.Length;
                packedBudget -= entry.CompressedLength;
                result = ScanEntry(entry, kind);
            }

            if (result.HasIncompleteCoverage)
            {
                incomplete++;
                firstIssue ??= $"{DisplayName(entry)}. {result.Detail}";
            }
            if (result.Status == ScanStatus.Incomplete)
            {
                continue;
            }

            inspected++;
            switch (result.Status)
            {
                case ScanStatus.OverflowIndicator:
                    overflowIndicators++;
                    firstOverflow ??= DisplayName(entry);
                    break;
                case ScanStatus.BitmapInconsistency:
                    bitmapInconsistencies++;
                    firstInconsistency ??= DisplayName(entry);
                    break;
            }
        }

        string totals = $"Supported files inspected: {inspected}. Incomplete: {incomplete}.";
        if (nestedSkipped > 0)
            totals += $" Nested ZIPs skipped: {nestedSkipped}.";
        bool partial = incomplete > 0 || nestedSkipped > 0;
        if (overflowIndicators > 0)
        {
            return new(ScanStatus.OverflowIndicator, $"{totals}\nKnown indicators: {overflowIndicators}. "
                + $"Other bitmap inconsistencies: {bitmapInconsistencies}.\nFirst match: {firstOverflow}"
                + "\nVerify the source before opening files from this archive.", partial);
        }
        if (bitmapInconsistencies > 0)
        {
            return new(ScanStatus.BitmapInconsistency, $"{totals}\nBitmap inconsistencies: {bitmapInconsistencies}. "
                + $"First: {firstInconsistency}", partial);
        }
        if (incomplete > 0)
            return ScanResult.Incomplete($"{totals}\nFirst issue: {firstIssue}");
        if (nestedSkipped > 0)
            return ScanResult.Incomplete($"{totals}\nThis scan covers direct FLP, FST, BMP, and DIB entries.");
        if (inspected == 0)
            return new(ScanStatus.NoSupportedEntries, $"{totals}\nThis scan covers direct FLP, FST, BMP, and DIB entries.");
        return new(ScanStatus.NoIndicator, $"{totals}\nThis scan covers direct FLP, FST, BMP, and DIB entries.");
    }

    private static ScanResult ScanEntry(ZipArchiveEntry entry, InputKind kind)
    {
        try
        {
            using var content = entry.Open();
            using var buffer = new BufferedStream(content, ScanReader.BufferSize);
            return InputScanner.ScanContent(buffer, entry.Length, kind, entry.Crc32);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or NotSupportedException)
        {
            return ScanResult.Incomplete("The ZIP entry could not be read.");
        }
    }

    private static string DisplayName(ZipArchiveEntry entry)
    {
        string name = string.Concat(entry.FullName.Take(160).Select(character =>
            char.IsControl(character) || char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.Format
                ? ' '
                : character));
        return entry.FullName.Length > 160 ? name + "…" : name;
    }

    // Bound the central-directory read before ZipArchive materializes its list of entries.
    private static bool HasBoundedDirectory(FileStream file)
    {
        int tailLength = (int)Math.Min(file.Length, EndRecordSize + ushort.MaxValue);
        if (tailLength < EndRecordSize)
            return false;

        var tail = new byte[tailLength];
        long tailStart = file.Length - tailLength;
        file.Position = tailStart;
        file.ReadExactly(tail);

        int index = tail.AsSpan(0, tailLength - EndRecordSize + 4).LastIndexOf("PK\u0005\u0006"u8);
        if (index < 0)
            return false;

        var end = tail.AsSpan(index);
        ushort count = Read16(end, 10);
        uint size = Read32(end, 12);
        uint offset = Read32(end, 16);
        if (Read16(end, 20) != end.Length - EndRecordSize
            || Read32(end, 4) != 0 || Read16(end, 8) != count)
        {
            return false;
        }

        ulong directoryEnd = (ulong)(tailStart + index);
        if (offset != uint.MaxValue && DirectoryFits(count, size, offset, directoryEnd))
            return true;

        return HasBoundedZip64Directory(file, directoryEnd, count, size, offset);
    }

    private static bool HasBoundedZip64Directory(FileStream file, ulong endPosition,
        ushort classicCount, uint classicSize, uint classicOffset)
    {
        if (endPosition < Zip64LocatorSize + Zip64EndRecordSize)
            return false;

        ulong locatorPosition = endPosition - Zip64LocatorSize;
        Span<byte> locator = stackalloc byte[Zip64LocatorSize];
        file.Position = (long)locatorPosition;
        file.ReadExactly(locator);
        ulong end64Position = Read64(locator, 8);
        if (Read32(locator, 0) != 0x07064b50 || Read32(locator, 4) != 0 || Read32(locator, 16) != 1
            || end64Position > locatorPosition - Zip64EndRecordSize)
        {
            return false;
        }

        Span<byte> end64 = stackalloc byte[Zip64EndRecordSize];
        file.Position = (long)end64Position;
        file.ReadExactly(end64);
        ulong count = Read64(end64, 32);
        ulong size = Read64(end64, 40);
        ulong offset = Read64(end64, 48);
        return Read32(end64, 0) == 0x06064b50
            && Read64(end64, 4) == locatorPosition - end64Position - 12
            && Read64(end64, 16) == 0 && Read64(end64, 24) == count
            && (classicCount == ushort.MaxValue || classicCount == count)
            && (classicSize == uint.MaxValue || classicSize == size)
            && (classicOffset == uint.MaxValue || classicOffset == offset)
            && DirectoryFits(count, size, offset, end64Position);
    }

    private static bool DirectoryFits(ulong count, ulong size, ulong offset, ulong end) =>
        count <= MaxEntries && size <= MaxDirectoryBytes && offset <= end && size == end - offset;

    private static ushort Read16(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);

    private static uint Read32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);

    private static ulong Read64(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(bytes[offset..]);
}
