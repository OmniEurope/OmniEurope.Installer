using System.Buffers.Binary;
using System.Text;

namespace LyraEuropa.Installer.Pe;

/// <summary>Reads the Win32 resources of a PE file (an executable or a DLL, 32 or 64 bit) on any operating system.</summary>
internal static class PeResourceReader
{
    private const int DirectorySize = 16;
    private const int EntrySize = 8;
    private const int DataEntrySize = 16;
    private const uint HighBit = 0x80000000;
    private const int ResourceLevels = 3;

    /// <summary>The resources of the PE file at <paramref name="path"/>, empty when the file has none.</summary>
    /// <exception cref="InvalidDataException">The file is not a PE file or its resource directory is damaged.</exception>
    public static ResourceTree ReadFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Read(stream, path);
    }

    /// <summary>The resources of the PE file in <paramref name="stream"/>.</summary>
    public static ResourceTree Read(Stream stream, string description)
    {
        PeImage image = PeImage.Parse(stream, description);
        var tree = new ResourceTree();
        (uint rva, uint size) = image.ResourceDirectory;
        if (rva == 0 || size == 0)
        {
            return tree;
        }

        var section = image.SectionAt(rva) ?? throw new InvalidDataException($"{description}: the resource directory is outside every section.");
        uint sectionRva = (uint)section.VirtualAddress;
        long start = section.PointerToRawData + (rva - sectionRva);
        long end = (long)section.PointerToRawData + section.SizeOfRawData;
        if (start >= end || end > stream.Length)
        {
            throw new InvalidDataException($"{description}: the resource directory lies outside the file.");
        }

        byte[] blob = new byte[end - start];
        stream.Position = start;
        stream.ReadExactly(blob);
        new Walker(blob, rva, description, tree).ReadRoot();
        return tree;
    }

    // The tree has exactly three levels (type, name, language): a directory where a data entry belongs, or the reverse,
    // is refused, so the depth is capped by construction. Its size is capped too: directories may be shared between
    // entries, so a small hostile section could expand to billions of leaves; no tree may visit more entries than the
    // section can hold distinct 8-byte entries.
    private sealed class Walker(byte[] blob, uint blobRva, string description, ResourceTree tree)
    {
        private long _entryBudget = blob.Length / EntrySize;

        public void ReadRoot()
        {
            foreach ((ResourceId type, uint typeTarget) in Entries(0, 1))
            {
                foreach ((ResourceId name, uint nameTarget) in Entries((int)(typeTarget & ~HighBit), 2))
                {
                    foreach ((ResourceId language, uint dataTarget) in Entries((int)(nameTarget & ~HighBit), ResourceLevels))
                    {
                        tree.Set(type, name, language.Number, DataEntry((int)dataTarget));
                    }
                }
            }
        }

        private List<(ResourceId Id, uint Target)> Entries(int directory, int level)
        {
            Require(directory, DirectorySize);
            int named = BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(directory + 12));
            int numbered = BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(directory + 14));
            Require(directory + DirectorySize, (named + numbered) * EntrySize);
            _entryBudget -= named + numbered;
            if (_entryBudget < 0)
            {
                throw new InvalidDataException($"{description}: the resource tree has more entries than its section can hold.");
            }

            var entries = new List<(ResourceId, uint)>(named + numbered);
            for (int index = 0; index < named + numbered; index++)
            {
                int at = directory + DirectorySize + (index * EntrySize);
                uint name = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(at));
                uint target = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(at + 4));
                bool isDirectory = (target & HighBit) != 0;
                if (isDirectory == (level == ResourceLevels))
                {
                    throw new InvalidDataException($"{description}: the resource tree is not three levels deep (type, name, language).");
                }

                ResourceId id = (name & HighBit) != 0 ? ResourceId.OfText(ReadName((int)(name & ~HighBit))) : ResourceId.OfNumber((ushort)name);
                if (level == ResourceLevels && id.IsText)
                {
                    throw new InvalidDataException($"{description}: a language level entry has a name.");
                }

                entries.Add((id, target));
            }

            return entries;
        }

        private string ReadName(int at)
        {
            Require(at, 2);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(blob.AsSpan(at));
            Require(at + 2, 2 * length);
            return Encoding.Unicode.GetString(blob, at + 2, 2 * length);
        }

        private ResourceEntry DataEntry(int at)
        {
            Require(at, DataEntrySize);
            uint rva = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(at));
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(at + 4));
            uint codePage = BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(at + 8));
            long offset = (long)rva - blobRva;
            if (offset < 0 || offset + size > blob.Length)
            {
                throw new InvalidDataException($"{description}: a resource's data lies outside its section.");
            }

            return ResourceEntry.Deferred(codePage, () => blob.AsSpan((int)offset, (int)size).ToArray());
        }

        private void Require(int at, int length)
        {
            if (at < 0 || length < 0 || (long)at + length > blob.Length)
            {
                throw new InvalidDataException($"{description}: the resource directory is damaged.");
            }
        }
    }
}
