using System.Buffers.Binary;

namespace Precue;

internal static class FlpScanner
{
    private const int ContainerHeaderSize = 22;
    private const byte ExtendedEvent = 0xAC;
    private const byte PluginStateEvent = 213;

    internal static ScanResult Scan(ScanReader input, InputKind kind)
    {
        string type = kind == InputKind.Preset ? "FST preset" : "FLP project";
        if (input.Remaining < ContainerHeaderSize)
            return ScanResult.Incomplete($"The {type} header is missing or truncated.");

        Span<byte> chunk = stackalloc byte[8];
        input.ReadExactly(chunk);
        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
        if (!chunk[..4].SequenceEqual("FLhd"u8) || headerSize < 6 || headerSize > input.Remaining - 8)
            return ScanResult.Incomplete($"The {type} container is malformed or uses an unsupported layout.");

        input.Skip(headerSize);
        input.ReadExactly(chunk);
        if (!chunk[..4].SequenceEqual("FLdt"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]) != input.Remaining)
        {
            return ScanResult.Incomplete($"The {type} event chunk has an invalid size or signature.");
        }

        var result = ScanResult.NoIndicator();
        try
        {
            while (input.Remaining > 0)
            {
                if (!TryReadEventHeader(input, out uint eventId, out uint size))
                {
                    return result.WithIncompleteCoverage(
                        $"The {type} contains an invalid event length or unsupported extended event.");
                }
                if (size > input.Remaining)
                    return result.WithIncompleteCoverage($"The {type} contains a truncated event.");

                if (eventId != PluginStateEvent || result.Status == ScanStatus.OverflowIndicator)
                {
                    input.Skip(size);
                    continue;
                }

                if (BitmapScanner.ScanEmbedded(input, size) is { } finding
                    && (result.Status == ScanStatus.NoIndicator || finding.Status == ScanStatus.OverflowIndicator))
                {
                    result = finding;
                    if (result.Partial)
                        return result;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            return result.WithIncompleteCoverage($"The {type} event data could not be read.");
        }
        return result;
    }

    private static bool TryReadEventHeader(ScanReader input, out uint eventId, out uint size)
    {
        eventId = input.ReadByte();
        size = 0;
        uint kind = eventId >> 6;
        if (eventId == ExtendedEvent)
        {
            if (input.Remaining < 4)
                return false;
            Span<byte> extended = stackalloc byte[4];
            input.ReadExactly(extended);
            eventId = BinaryPrimitives.ReadUInt32LittleEndian(extended);
            uint tag = eventId >> 28;
            if (tag is not (0 or 4 or 8 or 12))
                return false;
            kind = tag >> 2;
        }

        if (kind == 3)
            return TryReadLength(input, out size);
        size = 1u << (int)kind;
        return true;
    }

    private static bool TryReadLength(ScanReader input, out uint size)
    {
        size = 0;
        for (int i = 0; input.Remaining > 0 && i < 5; i++)
        {
            byte next = input.ReadByte();
            if (i == 4 && next > 0x0f)
                return false;
            size |= (uint)(next & 0x7f) << (7 * i);
            if ((next & 0x80) == 0)
                return true;
        }
        return false;
    }
}
