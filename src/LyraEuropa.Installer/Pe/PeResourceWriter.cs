using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;

namespace LyraEuropa.Installer.Pe;

/// <summary>
/// Replaces the Win32 resources of a PE file in memory, on any operating system. The resources go into a <c>.rsrc</c>
/// section: the file's own when it is the last section (it is rewritten in place and may grow), otherwise a new section
/// at the end of the file while the old one is emptied and renamed <c>.rsrc0</c> (moving the sections behind it would
/// mean relocating every address that points into them). Anything after the last section (the certificate table and
/// other trailing data) is dropped, the certificate directory is cleared and the checksum is zeroed: a signature made
/// before the change would no longer be valid, and the checksum is verified only for drivers and system DLLs.
/// </summary>
internal static class PeResourceWriter
{
    private const int SectionHeaderSize = 40;
    private const int DebugEntrySize = 28;
    private const int DebugRawDataPointer = 24;
    private const uint ReadableInitializedData = 0x40000040;
    private const uint InitializedDataFlag = 0x40;
    private const string ResourceSectionName = ".rsrc";
    private const string RetiredSectionName = ".rsrc0";

    /// <summary>Returns <paramref name="file"/> with its resources replaced by <paramref name="resources"/>.</summary>
    /// <exception cref="InvalidDataException">
    /// The file is not a PE file, has fewer than the 5 data directories whose resource and certificate entries are
    /// patched, has a debug directory outside its section, or has no room for a new section header.
    /// </exception>
    public static byte[] Replace(byte[] file, ResourceTree resources, string description)
    {
        PeImage image = PeImage.Parse(new MemoryStream(file), description);
        if (!image.HasCertificateDirectory)
        {
            throw new InvalidDataException($"{description} declares {image.DataDirectoryCount} data directories: the resource and certificate entries need at least 5.");
        }

        int own = OwnSectionIndex(image);
        bool replaceInPlace = own >= 0 && IsLastSection(image, own);
        if (!replaceInPlace && !HasRoomForSectionHeader(image))
        {
            file = GrowHeaders(file, image);
            image = PeImage.Parse(new MemoryStream(file), description);
            own = OwnSectionIndex(image);
        }

        uint fileAlignment = (uint)image.Headers.PEHeader!.FileAlignment;
        uint sectionAlignment = (uint)image.Headers.PEHeader!.SectionAlignment;
        var sections = image.Headers.SectionHeaders;
        uint rawStart = replaceInPlace ? (uint)sections[own].PointerToRawData : Align(RawEnd(image), fileAlignment);
        uint virtualStart = replaceInPlace ? (uint)sections[own].VirtualAddress : Align(VirtualEnd(image), sectionAlignment);
        byte[] data = resources.Serialize(virtualStart);
        uint rawSize = Align((uint)data.Length, fileAlignment);

        byte[] output = new byte[rawStart + rawSize];
        file.AsSpan(0, (int)Math.Min(rawStart, (uint)file.Length)).CopyTo(output);
        data.CopyTo(output, (int)rawStart);

        int sectionHeader;
        if (replaceInPlace)
        {
            sectionHeader = image.SectionTableOffset + (SectionHeaderSize * own);
        }
        else
        {
            sectionHeader = image.SectionTableOffset + (SectionHeaderSize * sections.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(image.Headers.CoffHeaderStartOffset + 2), (ushort)(sections.Length + 1));
            if (own >= 0)
            {
                RetireOwnSection(image, output, sections[own], own);
            }
        }

        WriteSectionHeader(output, sectionHeader, ResourceSectionName, (uint)data.Length, virtualStart, rawSize, rawStart);
        PatchHeaders(image, output, virtualStart + (uint)data.Length, sectionAlignment, data.Length == 0 ? (0u, 0u) : (virtualStart, (uint)data.Length));
        return output;
    }

    private static uint RawEnd(PeImage image) => image.Headers.SectionHeaders.Length == 0
        ? (uint)image.Headers.PEHeader!.SizeOfHeaders
        : image.Headers.SectionHeaders.Max(section => (uint)(section.PointerToRawData + section.SizeOfRawData));

    private static uint VirtualEnd(PeImage image) => image.Headers.SectionHeaders.Length == 0
        ? (uint)image.Headers.PEHeader!.SectionAlignment
        : image.Headers.SectionHeaders.Max(section => (uint)section.VirtualAddress + Math.Max((uint)section.VirtualSize, (uint)section.SizeOfRawData));

    private static bool IsLastSection(PeImage image, int index)
    {
        SectionHeader section = image.Headers.SectionHeaders[index];
        return (uint)(section.PointerToRawData + section.SizeOfRawData) == RawEnd(image)
            && (uint)section.VirtualAddress + Math.Max((uint)section.VirtualSize, (uint)section.SizeOfRawData) == VirtualEnd(image);
    }

    private static int OwnSectionIndex(PeImage image)
    {
        (uint resourceRva, _) = image.ResourceDirectory;
        return resourceRva == 0 ? -1 : IndexOfOwnSection(image.Headers.SectionHeaders, resourceRva);
    }

    private static bool HasRoomForSectionHeader(PeImage image)
    {
        int end = image.SectionTableOffset + (SectionHeaderSize * (image.Headers.SectionHeaders.Length + 1));
        int firstData = image.Headers.SectionHeaders.Where(section => section.SizeOfRawData > 0).Select(section => section.PointerToRawData).DefaultIfEmpty(int.MaxValue).Min();
        return end <= Math.Min(image.Headers.PEHeader!.SizeOfHeaders, firstData);
    }

    // Makes room for one more section header by growing the headers by one file alignment: the sections' raw data moves
    // forward by that much, and so does every field that holds a file offset (the section raw pointers, the symbol
    // table pointer and the raw data pointers of the debug directory entries). Every address (RVA) stays the same.
    private static byte[] GrowHeaders(byte[] file, PeImage image)
    {
        int growth = image.Headers.PEHeader!.FileAlignment;
        int headers = image.Headers.PEHeader.SizeOfHeaders;
        var sections = image.Headers.SectionHeaders;
        int firstVirtual = sections.Length == 0 ? int.MaxValue : sections.Min(section => section.VirtualAddress);
        if (headers > file.Length)
        {
            throw new InvalidDataException($"{image.Description} declares headers longer than the file.");
        }

        if (headers + growth > firstVirtual)
        {
            throw new InvalidDataException($"{image.Description} has no room in its headers for a new section.");
        }

        byte[] grown = new byte[file.Length + growth];
        file.AsSpan(0, headers).CopyTo(grown);
        file.AsSpan(headers).CopyTo(grown.AsSpan(headers + growth));
        BinaryPrimitives.WriteUInt32LittleEndian(grown.AsSpan(image.OptionalHeaderOffset + PeImage.SizeOfHeadersField), (uint)(headers + growth));
        for (int index = 0; index < sections.Length; index++)
        {
            if (sections[index].PointerToRawData != 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(grown.AsSpan(image.SectionTableOffset + (SectionHeaderSize * index) + 20), (uint)(sections[index].PointerToRawData + growth));
            }
        }

        int symbols = image.Headers.CoffHeader!.PointerToSymbolTable;
        if (symbols != 0)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(grown.AsSpan(image.Headers.CoffHeaderStartOffset + 8), (uint)(symbols + growth));
        }

        MoveDebugEntries(image, grown, growth);
        return grown;
    }

    // The debug table must lie inside the raw data of its section, and each raw data pointer inside the original file.
    private static void MoveDebugEntries(PeImage image, byte[] grown, int growth)
    {
        var debug = image.Headers.PEHeader!.DebugTableDirectory;
        SectionHeader? holder = !image.HasDebugDirectory || debug.Size == 0 ? null : image.SectionAt((uint)debug.RelativeVirtualAddress);
        if (holder is not { } section)
        {
            return;
        }

        long offset = (long)(uint)debug.RelativeVirtualAddress - (uint)section.VirtualAddress;
        long table = section.PointerToRawData + offset + growth;
        if (section.PointerToRawData < 0 || offset + (uint)debug.Size > section.SizeOfRawData || table + (uint)debug.Size > grown.Length)
        {
            throw new InvalidDataException($"{image.Description}: the debug directory lies outside the raw data of its section.");
        }

        for (int entry = 0; entry + DebugEntrySize <= debug.Size; entry += DebugEntrySize)
        {
            int pointer = (int)table + entry + DebugRawDataPointer;
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(grown.AsSpan(pointer));
            if (value > grown.Length - growth)
            {
                throw new InvalidDataException($"{image.Description}: a debug entry points past the end of the file.");
            }

            if (value != 0)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(grown.AsSpan(pointer), value + (uint)growth);
            }
        }
    }

    private static int IndexOfOwnSection(System.Collections.Immutable.ImmutableArray<SectionHeader> sections, uint resourceRva)
    {
        for (int index = 0; index < sections.Length; index++)
        {
            if ((uint)sections[index].VirtualAddress == resourceRva)
            {
                return index;
            }
        }

        return -1;
    }

    // The old resource section is no longer referenced: its bytes are cleared so no stale manifest or icon stays in the file.
    private static void RetireOwnSection(PeImage image, byte[] output, SectionHeader section, int index)
    {
        output.AsSpan(section.PointerToRawData, section.SizeOfRawData).Clear();
        int at = image.SectionTableOffset + (SectionHeaderSize * index);
        output.AsSpan(at, 8).Clear();
        Encoding.ASCII.GetBytes(RetiredSectionName, output.AsSpan(at));
    }

    private static void WriteSectionHeader(byte[] output, int at, string name, uint virtualSize, uint virtualAddress, uint rawSize, uint rawPointer)
    {
        output.AsSpan(at, SectionHeaderSize).Clear();
        Encoding.ASCII.GetBytes(name, output.AsSpan(at));
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at + 8), virtualSize);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at + 12), virtualAddress);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at + 16), rawSize);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at + 20), rawPointer);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(at + 36), ReadableInitializedData);
    }

    private static void PatchHeaders(PeImage image, byte[] output, uint virtualEnd, uint sectionAlignment, (uint Rva, uint Size) resourceDirectory)
    {
        int optional = image.OptionalHeaderOffset;
        uint imageSize = Align(virtualEnd, sectionAlignment);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(optional + PeImage.SizeOfImageField), imageSize);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(optional + PeImage.CheckSumField), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(image.ResourceDirectoryOffset), resourceDirectory.Rva);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(image.ResourceDirectoryOffset + 4), resourceDirectory.Size);
        output.AsSpan(image.CertificateDirectoryOffset, 8).Clear();

        // Re-read the patched section table to total the initialized data.
        var patched = PeImage.Parse(new MemoryStream(output), image.Description);
        uint initialized = 0;
        foreach (SectionHeader section in patched.Headers.SectionHeaders.Where(section => ((uint)section.SectionCharacteristics & InitializedDataFlag) != 0))
        {
            initialized += (uint)section.SizeOfRawData;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(optional + PeImage.SizeOfInitializedDataField), initialized);
    }

    private static uint Align(uint value, uint alignment) => alignment == 0 ? value : (value + alignment - 1) / alignment * alignment;
}
