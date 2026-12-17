using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace OmniEurope.Installer.Tests;

/// <summary>
/// A strict reader of single-folder MSZIP cabinets, written from the MS-CAB format so the cabinets can be checked on
/// every platform (expand.exe exists only on Windows). Each data block must carry a valid checksum and inflate on its
/// own to its declared size: a block that refers to the previous block's window is refused, not guessed.
/// </summary>
internal static class CabinetReader
{
    /// <summary>The files of the cabinet, by their stored name.</summary>
    public static IReadOnlyDictionary<string, byte[]> Extract(byte[] cabinet)
    {
        ReadOnlySpan<byte> span = cabinet;
        if (!span[..4].SequenceEqual("MSCF"u8) || BinaryPrimitives.ReadUInt32LittleEndian(span[8..]) != cabinet.Length)
        {
            throw new InvalidDataException("Not a complete MS-CAB cabinet.");
        }

        int filesOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[16..]);
        int folders = BinaryPrimitives.ReadUInt16LittleEndian(span[26..]);
        int fileCount = BinaryPrimitives.ReadUInt16LittleEndian(span[28..]);
        if (folders != 1 || BinaryPrimitives.ReadUInt16LittleEndian(span[30..]) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(span[42..]) != 1)
        {
            throw new InvalidDataException("Expected one MSZIP folder and no reserved or chained cabinet.");
        }

        byte[] folder = Inflate(cabinet, (int)BinaryPrimitives.ReadUInt32LittleEndian(span[36..]), BinaryPrimitives.ReadUInt16LittleEndian(span[40..]));
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        int offset = filesOffset;
        for (int index = 0; index < fileCount; index++)
        {
            int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[offset..]);
            int start = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[(offset + 4)..]);
            int nameEnd = cabinet.AsSpan(offset + 16).IndexOf((byte)0);
            string name = Encoding.UTF8.GetString(cabinet, offset + 16, nameEnd);
            files.Add(name, folder[start..(start + length)]);
            offset += 16 + nameEnd + 1;
        }

        return files;
    }

    private static byte[] Inflate(byte[] cabinet, int offset, int blocks)
    {
        using var folder = new MemoryStream();
        for (int block = 0; block < blocks; block++)
        {
            uint checksum = BinaryPrimitives.ReadUInt32LittleEndian(cabinet.AsSpan(offset));
            int compressed = BinaryPrimitives.ReadUInt16LittleEndian(cabinet.AsSpan(offset + 4));
            int uncompressed = BinaryPrimitives.ReadUInt16LittleEndian(cabinet.AsSpan(offset + 6));
            byte[] data = cabinet[(offset + 8)..(offset + 8 + compressed)];
            if (Checksum(cabinet.AsSpan(offset + 4, 4), Checksum(data, 0)) != checksum || data[0] != 'C' || data[1] != 'K')
            {
                throw new InvalidDataException($"Cabinet block {block}: bad checksum or MSZIP signature.");
            }

            using var inflater = new DeflateStream(new MemoryStream(data, 2, data.Length - 2), CompressionMode.Decompress);
            using var output = new MemoryStream();
            inflater.CopyTo(output);
            if (output.Length != uncompressed)
            {
                throw new InvalidDataException($"Cabinet block {block} inflates to {output.Length} bytes, {uncompressed} declared.");
            }

            output.WriteTo(folder);
            offset += 8 + compressed;
        }

        return folder.ToArray();
    }

    // MS-CAB checksum, from the format: XOR of little-endian 32-bit words, then the remaining bytes packed first-high.
    private static uint Checksum(ReadOnlySpan<byte> data, uint seed)
    {
        uint checksum = seed;
        int whole = data.Length / 4 * 4;
        for (int index = 0; index < whole; index += 4)
        {
            checksum ^= BinaryPrimitives.ReadUInt32LittleEndian(data[index..]);
        }

        uint tail = 0;
        foreach (byte value in data[whole..])
        {
            tail = (tail << 8) | value;
        }

        return checksum ^ tail;
    }
}
