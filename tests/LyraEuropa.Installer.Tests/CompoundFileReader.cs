using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// An independent, strict reader of a version 3 compound file, written from the MS-CFB layout and not from the writer:
/// it follows the DIFAT, FAT, mini FAT and directory and refuses anything inconsistent (a sector used twice, a chain
/// that does not end, a red-black tree that is not one).
/// </summary>
internal sealed class CompoundFileReader
{
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint FreeSector = 0xFFFFFFFF;
    private const uint NoStream = 0xFFFFFFFF;

    private readonly byte[] _file;
    private readonly uint[] _fat;
    private readonly uint[] _miniFat;
    private readonly byte[] _miniStream;
    private readonly List<Entry> _entries = [];
    private readonly HashSet<uint> _usedSectors = [];
    private readonly List<(string Name, byte[] Data)> _streams;

    public CompoundFileReader(byte[] file)
    {
        _file = file;
        Check(file.Length >= 512 && (file.Length - 512) % 512 == 0, "the file is a whole number of 512-byte sectors after the header");
        Check(file.AsSpan(0, 8).SequenceEqual(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }), "signature");
        Check(U16(26) == 3 && U16(28) == 0xFFFE && U16(30) == 9 && U16(32) == 6 && U32(56) == 4096, "version 3 header constants");
        _fat = ReadFat();
        List<uint> directoryChain = Chain(U32(48), _fat);
        byte[] directory = Concatenate(directoryChain);
        for (int offset = 0; offset < directory.Length; offset += 128)
        {
            _entries.Add(ParseEntry(directory.AsSpan(offset, 128)));
        }

        Check(_entries[0].Type == 5, "entry 0 is the root storage");
        _miniFat = ToUInts(Concatenate(Chain(U32(60), _fat)));
        _miniStream = _entries[0].Size == 0 ? [] : Read(_entries[0].Start, _entries[0].Size, _fat, SectorOffset);
        CheckTree();
        _streams = ReadStreams();
        Check(_usedSectors.Count == (file.Length - 512) / 512, "every sector of the file is used exactly once");
    }

    public Guid RootClass => _entries[0].Class;

    public IReadOnlyList<(string Name, byte[] Data)> Streams() => _streams;

    private List<(string Name, byte[] Data)> ReadStreams()
    {
        var streams = new List<(string, byte[])>();
        Walk(_entries[0].Child, id =>
        {
            Entry entry = _entries[(int)id];
            Check(entry.Type == 2, $"'{entry.Name}' is a stream");
            streams.Add((entry.Name, entry.Size < 4096
                ? Read(entry.Start, entry.Size, _miniFat, miniSector => (long)miniSector * 64, _miniStream)
                : Read(entry.Start, entry.Size, _fat, SectorOffset)));
        });
        return streams;
    }

    /// <summary>Whether the directory tree is a valid red-black tree (search order, no red node under a red one, equal black height).</summary>
    public int CheckTree()
    {
        if (_entries[0].Child == NoStream)
        {
            return 0;
        }

        Check(_entries[(int)_entries[0].Child].Black, "the root of the tree is black");
        return BlackHeight(_entries[0].Child, null, null);
    }

    private int BlackHeight(uint id, string? above, string? below)
    {
        if (id == NoStream)
        {
            return 1;
        }

        Entry entry = _entries[(int)id];
        Check(above is null || CompareNames(above, entry.Name) < 0, $"'{entry.Name}' sorts after its left ancestors");
        Check(below is null || CompareNames(entry.Name, below) < 0, $"'{entry.Name}' sorts before its right ancestors");
        foreach (uint child in new[] { entry.Left, entry.Right }.Where(child => child != NoStream && !entry.Black))
        {
            Check(_entries[(int)child].Black, $"red node '{entry.Name}' has a red child");
        }

        int left = BlackHeight(entry.Left, above, entry.Name);
        int right = BlackHeight(entry.Right, entry.Name, below);
        Check(left == right, $"the black height under '{entry.Name}' is the same on both sides");
        return left + (entry.Black ? 1 : 0);
    }

    private static int CompareNames(string left, string right) =>
        left.Length != right.Length ? left.Length.CompareTo(right.Length) : string.CompareOrdinal(left.ToUpperInvariant(), right.ToUpperInvariant());

    private void Walk(uint id, Action<uint> visit)
    {
        if (id == NoStream)
        {
            return;
        }

        Walk(_entries[(int)id].Left, visit);
        visit(id);
        Walk(_entries[(int)id].Right, visit);
    }

    private uint[] ReadFat()
    {
        var fatSectors = new List<uint>();
        for (int index = 0; index < 109; index++)
        {
            uint sector = U32(76 + (4 * index));
            if (sector != FreeSector)
            {
                fatSectors.Add(sector);
            }
        }

        uint difat = U32(68);
        for (uint count = 0; count < U32(72); count++)
        {
            Check(difat != EndOfChain, "the DIFAT chain is as long as announced");
            Claim(difat);
            long offset = SectorOffset(difat);
            for (int entry = 0; entry < 127; entry++)
            {
                uint sector = BinaryPrimitives.ReadUInt32LittleEndian(_file.AsSpan((int)offset + (4 * entry)));
                if (sector != FreeSector)
                {
                    fatSectors.Add(sector);
                }
            }

            difat = BinaryPrimitives.ReadUInt32LittleEndian(_file.AsSpan((int)offset + 508));
        }

        Check(difat == EndOfChain, "the DIFAT chain ends");
        Check(fatSectors.Count == U32(44), "the FAT sector count matches the header");
        foreach (uint sector in fatSectors)
        {
            Claim(sector);
        }

        return ToUInts(Concatenate(fatSectors));
    }

    private List<uint> Chain(uint start, uint[] fat)
    {
        var chain = new List<uint>();
        for (uint sector = start; sector != EndOfChain; sector = fat[sector])
        {
            Check(chain.Count <= fat.Length, "a chain ends");
            chain.Add(sector);
            Claim(sector);
        }

        return chain;
    }

    private byte[] Read(uint start, long size, uint[] table, Func<uint, long> offsetOf, byte[]? source = null)
    {
        byte[] bytes = new byte[size];
        int sectorSize = source is null ? 512 : 64;
        int copied = 0;
        uint sector = start;
        while (copied < size)
        {
            Check(sector != EndOfChain, "the chain is as long as the stream size");
            int length = (int)Math.Min(sectorSize, size - copied);
            (source ?? _file).AsSpan((int)offsetOf(sector), length).CopyTo(bytes.AsSpan(copied));
            copied += length;
            if (source is null)
            {
                Claim(sector);
            }

            sector = table[sector];
        }

        Check(sector == EndOfChain, "the chain ends where the stream size says");
        return bytes;
    }

    private byte[] Concatenate(IEnumerable<uint> sectors) =>
        [.. sectors.SelectMany(sector => _file.AsSpan((int)SectorOffset(sector), 512).ToArray())];

    private static long SectorOffset(uint sector) => 512L * (sector + 1);

    // The file is little-endian, as is every machine the tests run on.
    private static uint[] ToUInts(byte[] bytes) => MemoryMarshal.Cast<byte, uint>(bytes).ToArray();

    private void Claim(uint sector) => Check(_usedSectors.Add(sector), $"sector {sector} is used once");

    private ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(_file.AsSpan(offset));

    private uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(_file.AsSpan(offset));

    private static Entry ParseEntry(ReadOnlySpan<byte> raw)
    {
        int nameBytes = BinaryPrimitives.ReadUInt16LittleEndian(raw[64..]);
        string name = nameBytes < 2 ? string.Empty : Encoding.Unicode.GetString(raw[..(nameBytes - 2)]);
        return new Entry(name, raw[66], raw[67] == 1, BinaryPrimitives.ReadUInt32LittleEndian(raw[68..]),
            BinaryPrimitives.ReadUInt32LittleEndian(raw[72..]), BinaryPrimitives.ReadUInt32LittleEndian(raw[76..]),
            new Guid(raw.Slice(80, 16)), BinaryPrimitives.ReadUInt32LittleEndian(raw[116..]), BinaryPrimitives.ReadInt64LittleEndian(raw[120..]));
    }

    private static void Check(bool condition, string expectation)
    {
        if (!condition)
        {
            throw new InvalidDataException($"Not a valid compound file: expected {expectation}.");
        }
    }

    private sealed record Entry(string Name, byte Type, bool Black, uint Left, uint Right, uint Child, Guid Class, uint Start, long Size);
}
