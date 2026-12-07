using System.Buffers;

namespace Precue;

internal sealed class ScanReader(Stream input, long length, uint? expectedCrc) : IDisposable
{
    internal const int BufferSize = 64 * 1024;
    private uint checksum = uint.MaxValue;
    private byte[]? skipBuffer;

    internal long Remaining { get; private set; } = length;

    internal byte ReadByte()
    {
        Require(1);
        int value = input.ReadByte();
        if (value < 0)
            throw new EndOfStreamException();
        Remaining--;
        if (expectedCrc.HasValue)
            checksum = ZipChecksum.Update(checksum, (byte)value);
        return (byte)value;
    }

    internal void ReadExactly(Span<byte> bytes)
    {
        Require(bytes.Length);
        input.ReadExactly(bytes);
        Remaining -= bytes.Length;
        if (expectedCrc.HasValue)
            checksum = ZipChecksum.Update(checksum, bytes);
    }

    internal void Skip(long count)
    {
        Require(count);
        if (count == 0)
            return;

        if (!expectedCrc.HasValue && input.CanSeek)
        {
            input.Seek(count, SeekOrigin.Current);
            Remaining -= count;
            return;
        }

        if (count <= 32)
        {
            Span<byte> small = stackalloc byte[(int)count];
            ReadExactly(small);
            return;
        }

        skipBuffer ??= ArrayPool<byte>.Shared.Rent(BufferSize);
        while (count > 0)
        {
            int chunk = (int)Math.Min(count, BufferSize);
            ReadExactly(skipBuffer.AsSpan(0, chunk));
            count -= chunk;
        }
    }

    internal ScanResult Finish(ScanResult result)
    {
        Skip(Remaining);
        if (input.CanSeek && input.Position > input.Length)
            return result.WithIncompleteCoverage("The file is shorter than its reported size.");
        if (input.ReadByte() != -1)
            return result.WithIncompleteCoverage("The file is larger than its reported size.");
        if (expectedCrc is { } crc && ~checksum != crc)
            return result.WithIncompleteCoverage("The ZIP entry checksum does not match its contents.");
        return result;
    }

    private void Require(long count)
    {
        if (count < 0 || count > Remaining)
            throw new EndOfStreamException();
    }

    public void Dispose()
    {
        if (skipBuffer is not null)
            ArrayPool<byte>.Shared.Return(skipBuffer);
    }
}
