using System.Buffers.Binary;
using System.Text;

namespace OmniEurope.Installer.Compound;

/// <summary>
/// Reads the streams of a compound file (the container of an MSI database) from a seekable stream, version 3 (512-byte
/// sectors, what the managed writer produces) or version 4 (4096-byte sectors, what msi.dll produces): it follows
/// the DIFAT, the FAT, the mini FAT and the directory, and loads only the streams that are asked for, so a package with
/// a large embedded cabinet is not read into memory. It is the reading counterpart of <see cref="CompoundFileWriter"/>.
/// </summary>
internal sealed class CompoundFileReader
{
    private const int HeaderSize = 512;
    private const int Version3Shift = 9;
    private const int Version4Shift = 12;
    private const int EntryNameBytes = 64;
    private const byte StreamType = 2;
    private const byte RootType = 5;

    private readonly Stream _stream;
    private readonly int _sectorSize;
    private readonly string _description;
    private readonly uint[] _fat;
    private readonly uint[] _miniFat;
    private readonly byte[] _miniStream;
    private readonly Dictionary<string, (uint Start, long Size)> _streams = new(StringComparer.Ordinal);

    /// <summary>Reads the headers, the FAT and the directory of the compound file in <paramref name="stream"/>.</summary>
    /// <exception cref="InvalidDataException">The stream is not a version 3 compound file, or is damaged.</exception>
    public CompoundFileReader(Stream stream, string description)
    {
        _stream = stream;
        _description = description;
        byte[] header = ReadAt(0, HeaderSize);
        if (!header.AsSpan(0, 8).SequenceEqual(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }))
        {
            throw Damaged("it is not a compound file");
        }

        int shift = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(30));
        if (shift is not (Version3Shift or Version4Shift)
            || BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(32)) != 6
            || BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(56)) != CompoundFormat.MiniStreamCutoff)
        {
            throw Damaged("only compound files with 512-byte or 4096-byte sectors, 64-byte mini sectors and a 4096-byte mini stream cutoff are supported");
        }

        _sectorSize = 1 << shift;

        _fat = ReadFat(header);
        byte[] directory = ReadChain(U32(header, 48), _fat);
        _miniFat = ToUInts(ReadChain(U32(header, 60), _fat));
        Entry[] entries = Enumerable.Range(0, directory.Length / CompoundFormat.DirectoryEntrySize)
            .Select(index => ParseEntry(directory.AsSpan(index * CompoundFormat.DirectoryEntrySize, CompoundFormat.DirectoryEntrySize))).ToArray();
        if (entries.Length == 0 || entries[0].Type != RootType)
        {
            throw Damaged("it has no root entry");
        }

        _miniStream = entries[0].Size == 0 ? [] : ReadLarge(entries[0].Start, entries[0].Size);
        CollectStreams(entries);
    }

    /// <summary>The names of the streams, as stored.</summary>
    public IEnumerable<string> StreamNames => _streams.Keys;

    /// <summary>The bytes of the stream <paramref name="name"/>, or null when the file has no such stream.</summary>
    public byte[]? ReadStream(string name)
    {
        if (!_streams.TryGetValue(name, out (uint Start, long Size) stream))
        {
            return null;
        }

        return stream.Size < CompoundFormat.MiniStreamCutoff ? ReadMini(stream.Start, stream.Size) : ReadLarge(stream.Start, stream.Size);
    }

    private void CollectStreams(Entry[] entries)
    {
        var pending = new Stack<uint>();
        var seen = new HashSet<uint>();
        pending.Push(entries[0].Child);
        while (pending.Count > 0)
        {
            uint id = pending.Pop();
            if (id == CompoundFormat.NoStream)
            {
                continue;
            }

            if (id >= entries.Length || !seen.Add(id))
            {
                throw Damaged("its directory tree is damaged");
            }

            Entry entry = entries[id];
            pending.Push(entry.Left);
            pending.Push(entry.Right);
            if (entry.Type == StreamType)
            {
                _streams[entry.Name] = (entry.Start, entry.Size);
            }
        }
    }

    private uint[] ReadFat(byte[] header)
    {
        var fatSectors = new List<uint>();
        for (int index = 0; index < CompoundFormat.HeaderFatEntries; index++)
        {
            uint sector = U32(header, 76 + (4 * index));
            if (sector != CompoundFormat.FreeSector)
            {
                fatSectors.Add(sector);
            }
        }

        uint difat = U32(header, 68);
        for (uint count = U32(header, 72); count > 0 && difat != CompoundFormat.EndOfChain; count--)
        {
            byte[] sector = ReadSector(difat);
            for (int entry = 0; entry < (_sectorSize / 4) - 1; entry++)
            {
                uint fatSector = U32(sector, 4 * entry);
                if (fatSector != CompoundFormat.FreeSector)
                {
                    fatSectors.Add(fatSector);
                }
            }

            difat = U32(sector, _sectorSize - 4);
        }

        return ToUInts([.. fatSectors.SelectMany(ReadSector)]);
    }

    private byte[] ReadChain(uint start, uint[] fat)
    {
        var bytes = new List<byte>();
        int guard = 0;
        for (uint sector = start; sector != CompoundFormat.EndOfChain; sector = Next(fat, sector))
        {
            if (++guard > fat.Length)
            {
                throw Damaged("a sector chain does not end");
            }

            bytes.AddRange(ReadSector(sector));
        }

        return [.. bytes];
    }

    private byte[] ReadLarge(uint start, long size)
    {
        byte[] bytes = new byte[size];
        uint sector = start;
        for (long copied = 0; copied < size; copied += _sectorSize)
        {
            if (sector == CompoundFormat.EndOfChain)
            {
                throw Damaged("a stream is shorter than its declared size");
            }

            ReadSector(sector).AsSpan(0, (int)Math.Min(_sectorSize, size - copied)).CopyTo(bytes.AsSpan((int)copied));
            sector = Next(_fat, sector);
        }

        return bytes;
    }

    private byte[] ReadMini(uint start, long size)
    {
        byte[] bytes = new byte[size];
        uint sector = start;
        for (long copied = 0; copied < size; copied += CompoundFormat.MiniSectorSize)
        {
            long at = (long)sector * CompoundFormat.MiniSectorSize;
            if (sector == CompoundFormat.EndOfChain || at + CompoundFormat.MiniSectorSize > _miniStream.Length)
            {
                throw Damaged("a small stream lies outside the mini stream");
            }

            _miniStream.AsSpan((int)at, (int)Math.Min(CompoundFormat.MiniSectorSize, size - copied)).CopyTo(bytes.AsSpan((int)copied));
            sector = Next(_miniFat, sector);
        }

        return bytes;
    }

    private uint Next(uint[] table, uint sector) =>
        sector < table.Length ? table[sector] : throw Damaged("a sector chain leaves the allocation table");

    private byte[] ReadSector(uint sector) => ReadAt((long)_sectorSize * (sector + 1), _sectorSize);

    private byte[] ReadAt(long offset, int length)
    {
        byte[] bytes = new byte[length];
        if (offset < 0 || offset + length > _stream.Length)
        {
            throw Damaged("it is truncated");
        }

        _stream.Position = offset;
        _stream.ReadExactly(bytes);
        return bytes;
    }

    private static Entry ParseEntry(ReadOnlySpan<byte> raw)
    {
        int nameBytes = Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(raw[EntryNameBytes..]), EntryNameBytes);
        string name = nameBytes < 2 ? string.Empty : Encoding.Unicode.GetString(raw[..(nameBytes - 2)]);
        return new Entry(name, raw[66], BinaryPrimitives.ReadUInt32LittleEndian(raw[68..]), BinaryPrimitives.ReadUInt32LittleEndian(raw[72..]),
            BinaryPrimitives.ReadUInt32LittleEndian(raw[76..]), BinaryPrimitives.ReadUInt32LittleEndian(raw[116..]), BinaryPrimitives.ReadInt64LittleEndian(raw[120..]));
    }

    private static uint U32(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));

    private static uint[] ToUInts(byte[] bytes) =>
        [.. Enumerable.Range(0, bytes.Length / 4).Select(index => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4 * index)))];

    private InvalidDataException Damaged(string reason) => new($"{_description} is not a readable compound file: {reason}.");

    private sealed record Entry(string Name, byte Type, uint Left, uint Right, uint Child, uint Start, long Size);
}
