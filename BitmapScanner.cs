using System.Buffers;
using System.Buffers.Binary;

namespace Precue;

internal static class BitmapScanner
{
    private const int FileHeaderSize = 14;
    private const int CoreHeaderSize = 12;
    private const int InfoHeaderSize = 40;
    private const int HeaderProbeBytes = FileHeaderSize + 124;

    internal static ScanResult ScanFile(ScanReader input, InputKind kind)
    {
        long length = input.Remaining;
        Span<byte> header = stackalloc byte[(int)Math.Min(length, HeaderProbeBytes)];
        input.ReadExactly(header);
        return kind == InputKind.Bitmap ? ScanBmp(header, length) : InspectHeader(header, length, null, length);
    }

    private static ScanResult ScanBmp(ReadOnlySpan<byte> header, long bitmapLength)
    {
        if (!header.StartsWith("BM"u8))
            return ScanResult.Incomplete("The file is missing a BMP signature.");
        if (header.Length < FileHeaderSize)
            return Inconsistent("The BMP file header is truncated.");

        long dibLength = bitmapLength - FileHeaderSize;
        uint fileSize = Read32(header, 2);
        uint pixels = Read32(header, 10);
        long end = fileSize >= FileHeaderSize ? Math.Min(fileSize - (long)FileHeaderSize, dibLength) : dibLength;
        var result = InspectHeader(header[FileHeaderSize..], dibLength, pixels - (long)FileHeaderSize, end);
        if (result.Status != ScanStatus.NoIndicator)
            return result;

        if (Read32(header, 6) != 0 || pixels > fileSize || fileSize > bitmapLength)
            return Inconsistent("The BMP file header has inconsistent size, offset, or reserved fields.");
        return result;
    }

    internal static ScanResult? ScanEmbedded(ScanReader input, long length)
    {
        if (length < CoreHeaderSize)
        {
            input.Skip(length);
            return null;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(ScanReader.BufferSize + HeaderProbeBytes - 1);
        ScanResult? best = null;
        try
        {
            int carry = 0;
            bool atStart = true;
            while (length > 0)
            {
                int count = (int)Math.Min(length, ScanReader.BufferSize);
                input.ReadExactly(buffer.AsSpan(carry, count));
                length -= count;
                var window = buffer.AsSpan(0, carry + count);
                // Carry enough bytes to read complete headers that begin near a chunk boundary.
                int starts = length == 0 ? window.Length : window.Length - HeaderProbeBytes + 1;
                if (atStart && LooksLikeDib(window))
                {
                    long dibLength = window.Length + length;
                    var dib = InspectHeader(window, dibLength, null, dibLength);
                    if (dib.Status is ScanStatus.OverflowIndicator or ScanStatus.BitmapInconsistency)
                        best = dib;
                }
                atStart = false;

                var finding = best is { Status: ScanStatus.OverflowIndicator } ? best
                    : ScanWindow(window, starts, length);
                if (finding is { Status: ScanStatus.OverflowIndicator })
                {
                    best = finding;
                    input.Skip(length);
                    return finding;
                }
                best ??= finding;
                carry = window.Length - starts;
                window[starts..].CopyTo(buffer);
            }
            return best;
        }
        catch (Exception exception) when (best.HasValue && exception is (IOException or InvalidDataException))
        {
            return best.Value.WithIncompleteCoverage("The remaining embedded bitmap data could not be read.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static ScanResult? ScanWindow(ReadOnlySpan<byte> window, int starts, long unread)
    {
        ScanResult? inconsistency = null;
        int cursor = 0;
        while (cursor < starts)
        {
            int offset = window[cursor..].IndexOf("BM"u8);
            int at = cursor + offset;
            if (offset < 0 || at >= starts || window.Length - at < FileHeaderSize + CoreHeaderSize)
                break;

            var candidate = window[at..];
            cursor = at + 2;
            // Require recognizable bitmap metadata before examining arbitrary plugin bytes.
            if (!LooksLikeBitmap(candidate[FileHeaderSize..]))
                continue;

            var result = ScanBmp(candidate, candidate.Length + unread);
            if (result.Status == ScanStatus.OverflowIndicator)
                return result;
            if (result.Status == ScanStatus.BitmapInconsistency)
                inconsistency ??= result;
        }

        return inconsistency;
    }

    private static bool LooksLikeBitmap(ReadOnlySpan<byte> dib)
    {
        uint size = Read32(dib, 0);
        return size == CoreHeaderSize
            ? Read16(dib, 4) > 0 && Read16(dib, 6) > 0 && Read16(dib, 8) == 1
            : IsInfoHeader(size) && dib.Length >= InfoHeaderSize && HasInfoDimensions(dib);
    }

    private static bool LooksLikeDib(ReadOnlySpan<byte> dib) =>
        dib.Length >= CoreHeaderSize && LooksLikeBitmap(dib)
        && (Read32(dib, 0) == CoreHeaderSize
            ? Read16(dib, 10) is 1 or 4 or 8 or 24
            : IsKnownDepth(Read16(dib, 14), Read32(dib, 16)));

    private static ScanResult InspectHeader(ReadOnlySpan<byte> dib, long dibLength, long? pixelOffset, long end)
    {
        if (dib.Length < 4)
            return Inconsistent("The DIB header is truncated.");

        uint size = Read32(dib, 0);
        if (size != CoreHeaderSize && !IsInfoHeader(size))
            return ScanResult.Incomplete("The DIB header layout is unsupported.");
        if (size > dibLength || size > dib.Length)
            return Inconsistent("The DIB header is truncated.");

        long paletteEnd = Math.Min(pixelOffset ?? end, end);
        if (size == CoreHeaderSize)
        {
            ushort width = Read16(dib, 4);
            ushort height = Read16(dib, 6);
            ushort depth = Read16(dib, 10);
            if (width == 0 || height == 0 || Read16(dib, 8) != 1 || depth is not (1 or 4 or 8 or 24))
            {
                return Inconsistent("The core bitmap header has invalid dimensions, planes, or bit depth.");
            }

            uint entries = depth <= 8 ? 1u << depth : 0;
            long paletteLimit = size + entries * 3;
            if (paletteLimit > paletteEnd)
                return Inconsistent("The core bitmap color table cannot fit.");
            return InspectRows(width, height, depth, end - (pixelOffset ?? paletteLimit));
        }

        uint colors = Read32(dib, 32);
        if (size == InfoHeaderSize && colors > int.MaxValue)
        {
            return new(ScanStatus.OverflowIndicator,
                "A bitmap header matches the palette-count indicator for the known FL Studio vulnerability. Verify the source before opening the file.");
        }

        uint compression = Read32(dib, 16);
        ushort bitsPerPixel = Read16(dib, 14);
        if (!HasInfoDimensions(dib) || !IsKnownDepth(bitsPerPixel, compression))
            return Inconsistent("The bitmap header has invalid dimensions, planes, or bit depth.");

        uint paletteStart = size;
        if (size == InfoHeaderSize)
        {
            // With the original info header, color masks sit between the header and color table.
            paletteStart += compression switch { 3 => 12u, 6 => 16u, _ => 0u };
        }
        bool indexed = bitsPerPixel is 1 or 4 or 8;
        uint capacity = indexed ? 1u << bitsPerPixel : 0;
        uint entriesUsed = indexed && colors == 0 ? capacity : colors;
        long paletteLimitBytes = paletteStart + 4L * entriesUsed;
        if (paletteLimitBytes > paletteEnd || (indexed && entriesUsed > capacity))
        {
            return Inconsistent("The bitmap color table cannot fit within the available header and palette data.");
        }

        if (compression is 0 or 3 or 6)
        {
            ulong width = (ulong)BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
            ulong height = (ulong)Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(dib[8..]));
            return InspectRows(width, height, bitsPerPixel, end - (pixelOffset ?? paletteLimitBytes));
        }
        return ScanResult.NoIndicator();
    }

    private static ScanResult InspectRows(ulong width, ulong height, ushort depth, long available)
    {
        ulong stride = ((width * depth + 31) / 32) * 4;
        return available < 0 || height > (ulong)available / stride
            ? Inconsistent("The bitmap dimensions and row padding exceed the available pixel data.")
            : ScanResult.NoIndicator();
    }

    private static bool IsKnownDepth(ushort depth, uint compression) =>
        depth is 1 or 4 or 8 or 16 or 24 or 32 || (depth == 0 && compression is 4 or 5);

    private static bool IsInfoHeader(uint size) => size is 40 or 52 or 56 or 108 or 124;

    private static bool HasInfoDimensions(ReadOnlySpan<byte> dib) =>
        BinaryPrimitives.ReadInt32LittleEndian(dib[4..]) > 0 && Read32(dib, 8) != 0 && Read16(dib, 12) == 1;

    private static ushort Read16(ReadOnlySpan<byte> bytes, int at) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes[at..]);

    private static uint Read32(ReadOnlySpan<byte> bytes, int at) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes[at..]);

    private static ScanResult Inconsistent(string detail) => new(ScanStatus.BitmapInconsistency, detail);
}
