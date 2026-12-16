using System.Buffers.Binary;
using System.Text;

namespace OmniEurope.Installer.Compound;

/// <summary>
/// Writes a Microsoft compound file (the structured storage container an MSI database is made of, MS-CFB version 3,
/// 512-byte sectors) holding flat streams under its root storage, in managed code: no <c>msi.dll</c> and no
/// <c>ole32.dll</c>, so it runs on every platform. Streams of 4096 bytes or more use regular sectors, smaller ones the
/// mini stream (64-byte sectors).
/// </summary>
internal static class CompoundFileWriter
{
    public const int SectorSize = 512;
    public const int MiniSectorSize = 64;
    public const int MiniStreamCutoff = 4096;
    public const int MaxNameLength = 31;

    private const int HeaderFatEntries = 109;
    private const int FatEntriesPerSector = SectorSize / 4;
    private const int DifatEntriesPerSector = FatEntriesPerSector - 1;
    private const int DirectoryEntrySize = 128;
    private const uint FreeSector = 0xFFFFFFFF;
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint FatSector = 0xFFFFFFFD;
    private const uint DifatSector = 0xFFFFFFFC;
    private const uint NoStream = 0xFFFFFFFF;
    private const string RootName = "Root Entry";

    /// <summary>Writes <paramref name="streams"/> under a root storage of class <paramref name="rootClass"/>.</summary>
    public static void Write(Stream output, IReadOnlyList<CompoundStream> streams, Guid rootClass)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(streams);
        CompoundStream[] sorted = Sorted(streams);
        Layout layout = Layout.Plan(sorted);
        output.Write(Header(layout));
        foreach (byte[] sector in layout.Sectors(rootClass))
        {
            output.Write(sector);
        }
    }

    /// <summary>The order of the directory tree: shorter names first, then ordinal comparison of the upper-cased names.</summary>
    internal static int CompareNames(string left, string right) =>
        left.Length != right.Length ? left.Length.CompareTo(right.Length)
            : string.CompareOrdinal(left.ToUpperInvariant(), right.ToUpperInvariant());

    private static CompoundStream[] Sorted(IReadOnlyList<CompoundStream> streams)
    {
        foreach (CompoundStream stream in streams)
        {
            if (stream.Name.Length is 0 or > MaxNameLength || stream.Name.IndexOfAny(['/', '\\', ':', '!']) >= 0)
            {
                throw new ArgumentException($"'{stream.Name}' is not a valid stream name (1 to {MaxNameLength} characters, none of / \\ : !).", nameof(streams));
            }
        }

        CompoundStream[] sorted = [.. streams];
        Array.Sort(sorted, (a, b) => CompareNames(a.Name, b.Name));
        for (int index = 1; index < sorted.Length; index++)
        {
            if (CompareNames(sorted[index - 1].Name, sorted[index].Name) == 0)
            {
                throw new ArgumentException($"The stream name '{sorted[index].Name}' is used twice (names are compared ignoring case).", nameof(streams));
            }
        }

        return sorted;
    }

    private static byte[] Header(Layout layout)
    {
        byte[] header = new byte[SectorSize];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24), 0x003E);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(30), 9);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), 6);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), (uint)layout.FatSectorCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), (uint)layout.DirectoryStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(56), MiniStreamCutoff);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60), layout.MiniFatSectorCount == 0 ? EndOfChain : (uint)layout.MiniFatStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(64), (uint)layout.MiniFatSectorCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(68), layout.DifatSectorCount == 0 ? EndOfChain : (uint)layout.DifatStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(72), (uint)layout.DifatSectorCount);
        for (int index = 0; index < HeaderFatEntries; index++)
        {
            uint value = index < layout.FatSectorCount ? (uint)(layout.FatStart + index) : FreeSector;
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76 + (4 * index)), value);
        }

        return header;
    }

    /// <summary>Where every part of the file goes: mini stream, mini FAT, large streams, directory, FAT, DIFAT, in that order.</summary>
    private sealed class Layout
    {
        private readonly CompoundStream[] _streams;
        private readonly int[] _firstSector;
        private readonly byte[] _miniStream;
        private readonly uint[] _miniFat;
        private readonly int[] _miniFirst;

        private Layout(CompoundStream[] streams)
        {
            _streams = streams;
            _firstSector = new int[streams.Length];
            _miniFirst = new int[streams.Length];
            var mini = new List<byte>();
            var miniFat = new List<uint>();
            foreach ((CompoundStream stream, int index) in streams.Select((stream, index) => (stream, index)))
            {
                if (stream.Data.Length is 0 or >= MiniStreamCutoff)
                {
                    _miniFirst[index] = -1;
                    continue;
                }

                int count = (stream.Data.Length + MiniSectorSize - 1) / MiniSectorSize;
                _miniFirst[index] = miniFat.Count;
                for (int part = 0; part < count; part++)
                {
                    miniFat.Add(part == count - 1 ? EndOfChain : (uint)(miniFat.Count + 1));
                }

                mini.AddRange(stream.Data.ToArray());
                mini.AddRange(new byte[(count * MiniSectorSize) - stream.Data.Length]);
            }

            _miniStream = [.. mini];
            while (miniFat.Count % FatEntriesPerSector != 0)
            {
                miniFat.Add(FreeSector);
            }

            _miniFat = [.. miniFat];
        }

        public int MiniStreamSectorCount => (_miniStream.Length + SectorSize - 1) / SectorSize;

        public int MiniFatSectorCount => _miniFat.Length / FatEntriesPerSector;

        public int MiniFatStart => MiniStreamSectorCount;

        public int DirectoryStart { get; private set; }

        public int DirectorySectorCount => ((_streams.Length + 1) + 3) / 4;

        public int FatStart { get; private set; }

        public int FatSectorCount { get; private set; }

        public int DifatStart => FatStart + FatSectorCount;

        public int DifatSectorCount { get; private set; }

        public static Layout Plan(CompoundStream[] streams)
        {
            var layout = new Layout(streams);
            int next = layout.MiniStreamSectorCount + layout.MiniFatSectorCount;
            for (int index = 0; index < streams.Length; index++)
            {
                layout._firstSector[index] = next;
                next += layout._miniFirst[index] >= 0 ? 0 : (streams[index].Data.Length + SectorSize - 1) / SectorSize;
            }

            layout.DirectoryStart = next;
            int content = next + layout.DirectorySectorCount;
            layout.FatStart = content;
            int fat = 1;
            int difat = 0;
            while (true)
            {
                int needed = (content + fat + difat + FatEntriesPerSector - 1) / FatEntriesPerSector;
                int neededDifat = needed > HeaderFatEntries ? (needed - HeaderFatEntries + DifatEntriesPerSector - 1) / DifatEntriesPerSector : 0;
                if (needed == fat && neededDifat == difat)
                {
                    break;
                }

                fat = needed;
                difat = neededDifat;
            }

            layout.FatSectorCount = fat;
            layout.DifatSectorCount = difat;
            return layout;
        }

        /// <summary>Every sector after the header, in file order.</summary>
        public IEnumerable<byte[]> Sectors(Guid rootClass)
        {
            foreach (byte[] sector in Split(_miniStream))
            {
                yield return sector;
            }

            foreach (byte[] sector in Split(MiniFatBytes()))
            {
                yield return sector;
            }

            foreach (CompoundStream stream in _streams.Where((_, index) => _miniFirst[index] < 0))
            {
                foreach (byte[] sector in Split(stream.Data.ToArray()))
                {
                    yield return sector;
                }
            }

            foreach (byte[] sector in Split(DirectoryBytes(rootClass)))
            {
                yield return sector;
            }

            foreach (byte[] sector in Split(FatBytes()))
            {
                yield return sector;
            }

            foreach (byte[] sector in DifatSectors())
            {
                yield return sector;
            }
        }

        private static IEnumerable<byte[]> Split(byte[] data)
        {
            for (int offset = 0; offset < data.Length; offset += SectorSize)
            {
                byte[] sector = new byte[SectorSize];
                Array.Copy(data, offset, sector, 0, Math.Min(SectorSize, data.Length - offset));
                yield return sector;
            }
        }

        private byte[] MiniFatBytes()
        {
            byte[] bytes = new byte[_miniFat.Length * 4];
            for (int index = 0; index < _miniFat.Length; index++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 * index), _miniFat[index]);
            }

            return bytes;
        }

        private byte[] FatBytes()
        {
            uint[] fat = new uint[FatSectorCount * FatEntriesPerSector];
            Array.Fill(fat, FreeSector);
            Chain(fat, 0, MiniStreamSectorCount);
            Chain(fat, MiniFatStart, MiniFatSectorCount);
            for (int index = 0; index < _streams.Length; index++)
            {
                if (_miniFirst[index] < 0)
                {
                    Chain(fat, _firstSector[index], (_streams[index].Data.Length + SectorSize - 1) / SectorSize);
                }
            }

            Chain(fat, DirectoryStart, DirectorySectorCount);
            Array.Fill(fat, FatSector, FatStart, FatSectorCount);
            Array.Fill(fat, DifatSector, DifatStart, DifatSectorCount);
            byte[] bytes = new byte[fat.Length * 4];
            for (int index = 0; index < fat.Length; index++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 * index), fat[index]);
            }

            return bytes;
        }

        private static void Chain(uint[] fat, int first, int count)
        {
            for (int part = 0; part < count; part++)
            {
                fat[first + part] = part == count - 1 ? EndOfChain : (uint)(first + part + 1);
            }
        }

        private IEnumerable<byte[]> DifatSectors()
        {
            for (int sector = 0; sector < DifatSectorCount; sector++)
            {
                byte[] bytes = new byte[SectorSize];
                Array.Fill(bytes, (byte)0xFF);
                for (int entry = 0; entry < DifatEntriesPerSector; entry++)
                {
                    int fatIndex = HeaderFatEntries + (sector * DifatEntriesPerSector) + entry;
                    if (fatIndex < FatSectorCount)
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 * entry), (uint)(FatStart + fatIndex));
                    }
                }

                uint link = sector == DifatSectorCount - 1 ? EndOfChain : (uint)(DifatStart + sector + 1);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(SectorSize - 4), link);
                yield return bytes;
            }
        }

        private byte[] DirectoryBytes(Guid rootClass)
        {
            byte[] bytes = new byte[DirectorySectorCount * SectorSize];
            for (int offset = 0; offset < bytes.Length; offset += DirectoryEntrySize)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 68), NoStream);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 72), NoStream);
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 76), NoStream);
            }

            var tree = new DirectoryTree(_streams.Length);
            uint rootSector = _miniStream.Length == 0 ? EndOfChain : 0;
            WriteEntry(bytes, 0, RootName, 5, black: true, tree.Root, NoStream, NoStream, rootClass, rootSector, _miniStream.Length);
            for (int index = 0; index < _streams.Length; index++)
            {
                CompoundStream stream = _streams[index];
                uint start = _miniFirst[index] >= 0 ? (uint)_miniFirst[index] : stream.Data.Length == 0 ? EndOfChain : (uint)_firstSector[index];
                WriteEntry(bytes, index + 1, stream.Name, 2, !tree.IsRed(index), NoStream, tree.Left(index), tree.Right(index), Guid.Empty, start, stream.Data.Length);
            }

            return bytes;
        }

        private static void WriteEntry(byte[] bytes, int id, string name, byte type, bool black, uint child, uint left, uint right, Guid clsid, uint start, long size)
        {
            Span<byte> entry = bytes.AsSpan(id * DirectoryEntrySize, DirectoryEntrySize);
            Encoding.Unicode.GetBytes(name, entry);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[64..], (ushort)((name.Length + 1) * 2));
            entry[66] = type;
            entry[67] = black ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteUInt32LittleEndian(entry[68..], left);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[72..], right);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[76..], child);
            clsid.TryWriteBytes(entry[80..]);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[116..], start);
            BinaryPrimitives.WriteInt64LittleEndian(entry[120..], size);
        }
    }
}
