using System.Buffers.Binary;
using System.Text;

namespace LyraEuropa.Installer.Compound;

/// <summary>
/// Reads the streams of a compound file (the container of an MSI database) from a seekable stream, version 3 (512-byte
/// sectors, what the managed writer produces) or version 4 (4096-byte sectors, what msi.dll produces): it follows
/// the DIFAT, the FAT, the mini FAT and the directory, and loads only the streams that are asked for, so a package with
/// a large embedded cabinet is not read into memory. It is the reading counterpart of <see cref="CompoundFileWriter"/>.
/// Every chain is walked with a visited set and every sector id is checked against the sectors the file really holds,
/// and a declared stream size is checked against its chain before anything is allocated: a damaged or hostile file is
/// refused with an <see cref="InvalidDataException"/>, never an endless loop or an allocation it does not back.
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
    private readonly long _sectorCount;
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
        _sectorCount = (stream.Length / _sectorSize) - 1;

        _fat = ReadFat(header);
        byte[] directory = ReadChain(U32(header, 48), _fat);
        _miniFat = ToUInts(ReadChain(U32(header, 60), _fat));
        bool version3 = shift == Version3Shift;
        Entry[] entries = Enumerable.Range(0, directory.Length / CompoundFormat.DirectoryEntrySize)
            .Select(index => ParseEntry(directory.AsSpan(index * CompoundFormat.DirectoryEntrySize, CompoundFormat.DirectoryEntrySize), version3)).ToArray();
        if (entries.Length == 0 || entries[0].Type != RootType)
        {
            throw Damaged("it has no root entry");
        }

        _miniStream = entries[0].Size == 0 ? [] : ReadLarge(entries[0].Start, entries[0].Size, "the mini stream");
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

        if (stream.Size == 0)
        {
            return [];
        }

        return stream.Size < CompoundFormat.MiniStreamCutoff ? ReadMini(stream.Start, stream.Size, name) : ReadLarge(stream.Start, stream.Size, name);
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

    // The FAT sectors are listed by the 109 header slots, then by the DIFAT sectors, each holding (sector size / 4) - 1
    // FAT sector ids and the id of the next DIFAT sector. Neither list may hold more sectors than the file has, nor the
    // same sector twice.
    private uint[] ReadFat(byte[] header)
    {
        var fatSectors = new List<uint>();
        var seen = new HashSet<uint>();
        void Add(uint sector)
        {
            if (sector != CompoundFormat.FreeSector && sector != CompoundFormat.EndOfChain)
            {
                CheckSector(sector);
                if (!seen.Add(sector))
                {
                    throw Damaged("its allocation table lists a sector twice");
                }

                fatSectors.Add(sector);
            }
        }

        for (int index = 0; index < CompoundFormat.HeaderFatEntries; index++)
        {
            Add(U32(header, 76 + (4 * index)));
        }

        var difatSeen = new HashSet<uint>();
        uint difat = U32(header, 68);
        for (uint count = U32(header, 72); count > 0 && difat != CompoundFormat.EndOfChain; count--)
        {
            if (!difatSeen.Add(difat))
            {
                throw Damaged("its extended allocation table chain loops");
            }

            byte[] sector = ReadSector(difat);
            for (int entry = 0; entry < (_sectorSize / 4) - 1; entry++)
            {
                Add(U32(sector, 4 * entry));
            }

            difat = U32(sector, _sectorSize - 4);
        }

        return ToUInts([.. fatSectors.SelectMany(ReadSector)]);
    }

    // The sectors of the chain starting at start, in order: every id is inside the table and below limit (the sectors
    // of the file for the FAT, the sectors of the mini stream for the mini FAT), and a chain that comes back to a sector
    // it already passed is a loop.
    private List<uint> Chain(uint start, uint[] table, long limit, string what)
    {
        var sectors = new List<uint>();
        var seen = new HashSet<uint>();
        for (uint sector = start; sector != CompoundFormat.EndOfChain; sector = table[sector])
        {
            if (sector >= table.Length || sector >= limit)
            {
                throw Damaged($"the chain of {what} holds the sector id {sector:X8}, outside its allocation table or the file");
            }

            if (!seen.Add(sector))
            {
                throw Damaged($"the chain of {what} loops");
            }

            sectors.Add(sector);
        }

        return sectors;
    }

    private byte[] ReadChain(uint start, uint[] fat) => [.. Chain(start, fat, _sectorCount, "a header structure").SelectMany(ReadSector)];

    private byte[] ReadLarge(uint start, long size, string what)
    {
        List<uint> sectors = Chain(start, _fat, _sectorCount, what);
        CheckSize(size, (long)sectors.Count * _sectorSize, what);
        byte[] bytes = new byte[size];
        for (int index = 0; (long)index * _sectorSize < size; index++)
        {
            long copied = (long)index * _sectorSize;
            ReadSector(sectors[index]).AsSpan(0, (int)Math.Min(_sectorSize, size - copied)).CopyTo(bytes.AsSpan((int)copied));
        }

        return bytes;
    }

    private byte[] ReadMini(uint start, long size, string what)
    {
        List<uint> sectors = Chain(start, _miniFat, _miniStream.Length / CompoundFormat.MiniSectorSize, what);
        CheckSize(size, (long)sectors.Count * CompoundFormat.MiniSectorSize, what);
        byte[] bytes = new byte[size];
        for (int index = 0; (long)index * CompoundFormat.MiniSectorSize < size; index++)
        {
            long copied = (long)index * CompoundFormat.MiniSectorSize;
            long at = (long)sectors[index] * CompoundFormat.MiniSectorSize;
            _miniStream.AsSpan((int)at, (int)Math.Min(CompoundFormat.MiniSectorSize, size - copied)).CopyTo(bytes.AsSpan((int)copied));
        }

        return bytes;
    }

    // A declared size is checked against what its chain can hold before the bytes are allocated.
    private void CheckSize(long size, long capacity, string what)
    {
        if (size < 0 || size > Array.MaxLength)
        {
            throw Damaged($"{what} declares an impossible size of {size} bytes");
        }

        if (size > capacity)
        {
            throw Damaged($"{what} declares {size} bytes but its sector chain holds only {capacity}");
        }
    }

    private void CheckSector(uint sector)
    {
        if (sector >= _sectorCount)
        {
            throw Damaged($"the sector id {sector:X8} is outside the {_sectorCount} sectors of the file");
        }
    }

    private byte[] ReadSector(uint sector)
    {
        CheckSector(sector);
        return ReadAt((long)_sectorSize * (sector + 1L), _sectorSize);
    }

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

    // MS-CFB 2.6.3: in a version 3 file the high 32 bits of the stream size are not meaningful and are ignored.
    private static Entry ParseEntry(ReadOnlySpan<byte> raw, bool version3)
    {
        int nameBytes = Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(raw[EntryNameBytes..]), EntryNameBytes);
        string name = nameBytes < 2 ? string.Empty : Encoding.Unicode.GetString(raw[..(nameBytes - 2)]);
        long size = version3 ? BinaryPrimitives.ReadUInt32LittleEndian(raw[120..]) : BinaryPrimitives.ReadInt64LittleEndian(raw[120..]);
        return new Entry(name, raw[66], BinaryPrimitives.ReadUInt32LittleEndian(raw[68..]), BinaryPrimitives.ReadUInt32LittleEndian(raw[72..]),
            BinaryPrimitives.ReadUInt32LittleEndian(raw[76..]), BinaryPrimitives.ReadUInt32LittleEndian(raw[116..]), size);
    }

    private static uint U32(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));

    private static uint[] ToUInts(byte[] bytes) =>
        [.. Enumerable.Range(0, bytes.Length / 4).Select(index => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4 * index)))];

    private InvalidDataException Damaged(string reason) => new($"{_description} is not a readable compound file: {reason}.");

    private sealed record Entry(string Name, byte Type, uint Left, uint Right, uint Child, uint Start, long Size);
}
