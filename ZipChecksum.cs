namespace Precue;

internal static class ZipChecksum
{
    private const uint Polynomial = 0xEDB88320;
    private static readonly uint[] Table = CreateTable();

    internal static uint Update(uint checksum, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
            checksum = Update(checksum, value);
        return checksum;
    }

    internal static uint Update(uint checksum, byte value) =>
        Table[(checksum ^ value) & 0xff] ^ (checksum >> 8);

    private static uint[] CreateTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint current = index;
            for (int bit = 0; bit < 8; bit++)
                current = (current >> 1) ^ ((current & 1) == 0 ? 0u : Polynomial);
            table[index] = current;
        }
        return table;
    }
}
