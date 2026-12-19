using System.Buffers.Binary;
using System.Text;

namespace LyraEuropa.Installer.Pe;

/// <summary>
/// Writes a resource tree in the layout of a <c>.rsrc</c> section: the directory tables (root, types, names), the data
/// entries, the name strings, then the data of every resource, each part aligned on 4 bytes. A directory entry points
/// to a string or a subdirectory with its high bit set and to a data entry without it; a data entry holds the RVA
/// (not the section offset) of its data.
/// </summary>
internal sealed class ResourceSectionLayout
{
    private const int DirectorySize = 16;
    private const int EntrySize = 8;
    private const int DataEntrySize = 16;
    private const uint HighBit = 0x80000000;

    private readonly SortedDictionary<ResourceId, SortedDictionary<ResourceId, SortedDictionary<ushort, ResourceEntry>>> _types;
    private readonly Dictionary<object, int> _directories = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ResourceEntry, int> _dataEntries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> _strings = new(StringComparer.Ordinal);
    private readonly Dictionary<ResourceEntry, int> _dataOffsets = new(ReferenceEqualityComparer.Instance);
    private int _length;

    public ResourceSectionLayout(SortedDictionary<ResourceId, SortedDictionary<ResourceId, SortedDictionary<ushort, ResourceEntry>>> types)
    {
        _types = types;
    }

    /// <summary>The section bytes for a section placed at <paramref name="sectionRva"/>.</summary>
    public byte[] Build(uint sectionRva)
    {
        Plan();
        byte[] section = new byte[_length];
        WriteDirectory(section, 0, _types.Keys.ToList(), _types.Values.Cast<object>().ToList());
        foreach (var names in _types.Values)
        {
            WriteDirectory(section, _directories[names], names.Keys.ToList(), names.Values.Cast<object>().ToList());
            foreach (var (_, languages) in names)
            {
                WriteDirectory(section, _directories[languages], languages.Keys.Select(ResourceId.OfNumber).ToList(), languages.Values.Cast<object>().ToList());
                foreach (ResourceEntry entry in languages.Values)
                {
                    int at = _dataEntries[entry];
                    BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(at), sectionRva + (uint)_dataOffsets[entry]);
                    BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(at + 4), (uint)entry.Data.Length);
                    BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(at + 8), entry.CodePage);
                    entry.Data.CopyTo(section, _dataOffsets[entry]);
                }
            }
        }

        foreach ((string text, int at) in _strings)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(section.AsSpan(at), (ushort)text.Length);
            Encoding.Unicode.GetBytes(text, section.AsSpan(at + 2));
        }

        return section;
    }

    private void Plan()
    {
        int offset = DirectorySize + (EntrySize * _types.Count);
        foreach (var names in _types.Values)
        {
            _directories[names] = offset;
            offset += DirectorySize + (EntrySize * names.Count);
            foreach (var languages in names.Values)
            {
                _directories[languages] = offset;
                offset += DirectorySize + (EntrySize * languages.Count);
            }
        }

        foreach (ResourceEntry entry in _types.Values.SelectMany(names => names.Values).SelectMany(languages => languages.Values))
        {
            _dataEntries[entry] = offset;
            offset += DataEntrySize;
        }

        foreach (ResourceId id in _types.Keys.Concat(_types.Values.SelectMany(names => names.Keys)).Where(id => id.IsText))
        {
            if (_strings.TryAdd(id.Text!, offset))
            {
                offset = Align(offset + 2 + (2 * id.Text!.Length), 2);
            }
        }

        offset = Align(offset, 4);
        foreach (ResourceEntry entry in _dataEntries.Keys.OrderBy(entry => _dataEntries[entry]))
        {
            _dataOffsets[entry] = offset;
            offset = Align(offset + entry.Data.Length, 4);
        }

        _length = offset;
    }

    private void WriteDirectory(byte[] section, int at, List<ResourceId> ids, List<object> children)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(section.AsSpan(at + 12), (ushort)ids.Count(id => id.IsText));
        BinaryPrimitives.WriteUInt16LittleEndian(section.AsSpan(at + 14), (ushort)ids.Count(id => !id.IsText));
        for (int index = 0; index < ids.Count; index++)
        {
            int entryAt = at + DirectorySize + (EntrySize * index);
            uint name = ids[index].IsText ? HighBit | (uint)_strings[ids[index].Text!] : ids[index].Number;
            uint target = children[index] is ResourceEntry entry ? (uint)_dataEntries[entry] : HighBit | (uint)_directories[children[index]];
            BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(entryAt), name);
            BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(entryAt + 4), target);
        }
    }

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
