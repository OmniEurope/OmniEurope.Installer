using System.Buffers.Binary;
using System.Text;

namespace OmniEurope.Installer.Tests.Pe;

/// <summary>One section of a <see cref="PeFixture"/>: its name, its content and its characteristics.</summary>
internal sealed record FixtureSection(string Name, byte[] Data, uint Characteristics = 0x40000040);

/// <summary>
/// Builds a small but valid PE file from the format (DOS header, PE signature, COFF and optional headers of PE32 or
/// PE32+, section table, raw data aligned to 512 bytes, sections aligned to 4096 in memory), so the PE code runs the
/// same tests on every operating system. Written from the PE specification, not from the code under test.
/// </summary>
internal static class PeFixture
{
    public const int FileAlignment = 0x200;
    public const int SectionAlignment = 0x1000;

    /// <summary>The address of the <c>.rsrc</c> section of <see cref="Standard"/> (after the two pages of <c>.text</c>).</summary>
    public const int StandardResourceRva = 0x3000;
    private const int PeOffset = 0x80;
    private const int CoffSize = 20;

    /// <summary>Where the debug directory entry sits in the first section when <c>withDebugEntry</c> is true.</summary>
    public const int DebugMarkerOffset = 0x100;

    /// <summary>
    /// A PE file with <paramref name="sections"/>. <paramref name="resourceSection"/> is the index of the section the
    /// resource directory points at (-1 for none); <paramref name="headerSize"/> 0x200 leaves no room for another
    /// section header when three sections exist, 0x400 leaves room; <paramref name="withDebugEntry"/> adds a debug
    /// directory entry in the first section whose raw data pointer designates a marker 0x100 bytes into it.
    /// </summary>
    public static byte[] Build(bool pe32Plus, IReadOnlyList<FixtureSection> sections, int resourceSection = -1, int headerSize = 0x400,
        byte[]? overlay = null, bool withDebugEntry = false)
    {
        int optionalSize = pe32Plus ? 240 : 224;
        int tableOffset = PeOffset + 4 + CoffSize + optionalSize;
        var rawPointers = new List<int>();
        int raw = headerSize;
        foreach (FixtureSection section in sections)
        {
            rawPointers.Add(raw);
            raw += Align(section.Data.Length, FileAlignment);
        }

        byte[] file = new byte[raw + (overlay?.Length ?? 0)];
        file[0] = (byte)'M';
        file[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(0x3C), PeOffset);
        Encoding.ASCII.GetBytes("PE\0\0").CopyTo(file, PeOffset);

        int coff = PeOffset + 4;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(coff), pe32Plus ? (ushort)0x8664 : (ushort)0x14C);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(coff + 2), (ushort)sections.Count);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(coff + 16), (ushort)optionalSize);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(coff + 18), 0x0022);

        int optional = coff + CoffSize;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(optional), pe32Plus ? (ushort)0x20B : (ushort)0x10B);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(optional + 32), SectionAlignment);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(optional + 36), FileAlignment);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(optional + 40), 6);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(optional + 48), 6);
        int imageEnd = SectionAlignment;
        for (int index = 0; index < sections.Count; index++)
        {
            imageEnd += Align(sections[index].Data.Length, SectionAlignment);
        }

        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(optional + 56), (uint)imageEnd);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(optional + 60), (uint)headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(optional + 64), 0xABCD1234);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(optional + 68), 3);
        int numberOfDirectories = optional + (pe32Plus ? 108 : 92);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(numberOfDirectories), 16);
        int directories = numberOfDirectories + 4;

        int virtualAddress = SectionAlignment;
        for (int index = 0; index < sections.Count; index++)
        {
            FixtureSection section = sections[index];
            int header = tableOffset + (40 * index);
            Encoding.ASCII.GetBytes(section.Name).CopyTo(file, header);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(header + 8), (uint)section.Data.Length);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(header + 12), (uint)virtualAddress);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(header + 16), (uint)Align(section.Data.Length, FileAlignment));
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(header + 20), (uint)rawPointers[index]);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(header + 36), section.Characteristics);
            section.Data.CopyTo(file, rawPointers[index]);
            if (index == resourceSection)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directories + 16), (uint)virtualAddress);
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directories + 20), (uint)section.Data.Length);
            }

            virtualAddress += Align(section.Data.Length, SectionAlignment);
        }

        if (withDebugEntry)
        {
            // IMAGE_DEBUG_DIRECTORY: AddressOfRawData (RVA) at +20 and PointerToRawData (file offset) at +24.
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directories + 48), SectionAlignment);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directories + 52), 28);
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(rawPointers[0] + 20), (uint)(SectionAlignment + DebugMarkerOffset));
            BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(rawPointers[0] + 24), (uint)(rawPointers[0] + DebugMarkerOffset));
        }

        overlay?.CopyTo(file, raw);
        return file;
    }

    /// <summary>The usual .NET executable layout: <c>.text</c>, <c>.rsrc</c> holding <paramref name="resources"/>, <c>.reloc</c>.</summary>
    public static byte[] Standard(bool pe32Plus, byte[] resources, int headerSize = 0x400, byte[]? overlay = null, bool withDebugEntry = false) =>
        Build(pe32Plus,
        [
            new FixtureSection(".text", Pattern(0x1800, 1), 0x60000020),
            new FixtureSection(".rsrc", resources),
            new FixtureSection(".reloc", Pattern(12, 3), 0x42000040),
        ],
        resourceSection: 1, headerSize, overlay, withDebugEntry);

    /// <summary>Deterministic filler bytes.</summary>
    public static byte[] Pattern(int length, int seed) => [.. Enumerable.Range(0, length).Select(index => (byte)((index * 31) + seed))];

    private static int Align(int value, int alignment) => (value + alignment - 1) / alignment * alignment;
}
