using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using LyraEuropa.Installer.Pe;
using Shouldly;

namespace LyraEuropa.Installer.Tests.Pe;

/// <summary>
/// The PE resource reader and writer on crafted damaged files: a data directory table too short for the entries the
/// writer patches, a debug table outside its section, headers longer than the file and a resource tree whose shared
/// directories would expand without end. Each must end in an <see cref="InvalidDataException"/> (or, for a table that
/// simply has no resource entry, in an empty tree), never in a write past a structure or an endless walk.
/// </summary>
public sealed class PeHardeningTests
{
    private const int Pe32Directories = 96;

    [Theory]
    [InlineData(4)]
    [InlineData(2)]
    [InlineData(0)]
    public void The_writer_refuses_a_data_directory_table_without_the_certificate_entry(int count)
    {
        byte[] file = WithDirectoryCount(PeFixture.Standard(pe32Plus: false, SampleSection()), count);

        Should.Throw<InvalidDataException>(() => PeResourceWriter.Replace(file, new ResourceTree(), "short-table.exe"))
            .Message.ShouldContain("at least 5");
    }

    [Fact]
    public void The_reader_sees_no_resources_when_the_table_stops_before_the_resource_entry_and_reads_them_when_it_holds_it()
    {
        byte[] file = PeFixture.Standard(pe32Plus: false, SampleSection());

        PeResourceReader.Read(new MemoryStream(WithDirectoryCount(file, 2)), "two.exe").Types.ShouldBeEmpty();
        PeResourceReader.Read(new MemoryStream(WithDirectoryCount(file, 3)), "three.exe").Types.ShouldNotBeEmpty();
    }

    [Fact]
    public void A_data_directory_count_larger_than_the_optional_header_is_refused()
    {
        byte[] file = WithDirectoryCount(PeFixture.Standard(pe32Plus: false, SampleSection()), 17);

        Should.Throw<InvalidDataException>(() => PeResourceReader.Read(new MemoryStream(file), "long-table.exe")).Message.ShouldContain("long-table.exe");
        Should.Throw<InvalidDataException>(() => PeResourceWriter.Replace(file, new ResourceTree(), "long-table.exe")).Message.ShouldContain("long-table.exe");
    }

    [Fact]
    public void A_debug_table_outside_its_section_is_refused_when_the_headers_grow()
    {
        byte[] file = PeFixture.Standard(pe32Plus: false, SampleSection(), headerSize: 0x200, withDebugEntry: true);
        int directories = Headers(file).PEHeaderStartOffset + Pe32Directories;
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directories + 52), 0x10000);

        Should.Throw<InvalidDataException>(() => PeResourceWriter.Replace(file, new ResourceTree(), "debug.exe")).Message.ShouldContain("debug directory");
    }

    [Theory]
    [InlineData(0x80000200u)]
    [InlineData(0xFFFFFE00u)]
    public void A_debug_table_in_a_section_whose_raw_data_offset_is_negative_is_refused_with_an_invalid_data_exception(uint rawPointer)
    {
        byte[] file = PeFixture.Standard(pe32Plus: false, SampleSection(), headerSize: 0x200, withDebugEntry: true);
        PEHeaders headers = Headers(file);
        int sectionTable = headers.PEHeaderStartOffset + headers.CoffHeader.SizeOfOptionalHeader;
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(sectionTable + 20), rawPointer);

        Should.Throw<InvalidDataException>(() => PeResourceWriter.Replace(file, new ResourceTree(), "negative.exe")).Message.ShouldContain("negative.exe");
    }

    [Fact]
    public void A_debug_entry_pointing_past_the_file_is_refused_when_the_headers_grow()
    {
        byte[] file = PeFixture.Standard(pe32Plus: false, SampleSection(), headerSize: 0x200, withDebugEntry: true);
        int text = Headers(file).SectionHeaders[0].PointerToRawData;
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(text + 24), 0x7FFFFFFF);

        Should.Throw<InvalidDataException>(() => PeResourceWriter.Replace(file, new ResourceTree(), "debug.exe")).Message.ShouldContain("debug entry");
    }

    [Fact]
    public void A_debug_table_is_not_touched_when_the_data_directory_table_stops_before_it()
    {
        byte[] file = WithDirectoryCount(PeFixture.Standard(pe32Plus: false, SampleSection(), headerSize: 0x200, withDebugEntry: true), 6);
        int text = Headers(file).SectionHeaders[0].PointerToRawData;
        uint pointer = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(text + 24));

        byte[] result = PeResourceWriter.Replace(file, new ResourceTree(), "six.exe");

        int moved = Headers(result).SectionHeaders[0].PointerToRawData;
        moved.ShouldBe(text + PeFixture.FileAlignment);
        BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(moved + 24)).ShouldBe(pointer);
    }

    [Fact]
    public void Headers_declared_longer_than_the_file_are_refused()
    {
        byte[] file = PeFixture.Standard(pe32Plus: false, SampleSection(), headerSize: 0x200);
        int optional = Headers(file).PEHeaderStartOffset;
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(optional + 60), (uint)file.Length + 0x200);

        Should.Throw<InvalidDataException>(() => PeResourceWriter.Replace(file, new ResourceTree(), "headers.exe")).Message.ShouldContain("headers");
    }

    [Fact]
    public void A_resource_tree_whose_shared_directories_would_expand_beyond_its_section_is_refused()
    {
        byte[] file = PeFixture.Build(pe32Plus: false, [new FixtureSection(".rsrc", SharedDirectories(200))], resourceSection: 0);

        Should.Throw<InvalidDataException>(() => PeResourceReader.Read(new MemoryStream(file), "bomb.exe")).Message.ShouldContain("more entries");
    }

    [Fact]
    public void The_same_shared_layout_small_enough_to_fit_its_section_reads_every_leaf()
    {
        byte[] file = PeFixture.Build(pe32Plus: false, [new FixtureSection(".rsrc", SharedDirectories(2))], resourceSection: 0);

        ResourceTree tree = PeResourceReader.Read(new MemoryStream(file), "small.exe");

        tree.Types.Count().ShouldBe(2);
        tree.Languages(ResourceId.OfNumber(1), ResourceId.OfNumber(2)).ShouldBe([(ushort)0, (ushort)1]);
    }

    private static byte[] SampleSection()
    {
        var tree = new ResourceTree();
        tree.Set(ResourceId.OfNumber(24), ResourceId.OfNumber(1), 0, ResourceEntry.FromBytes([1, 2, 3, 4]));
        return tree.Serialize(PeFixture.StandardResourceRva);
    }

    // Three directories of count entries each: every type points at the same name directory, every name at the same
    // language directory, every language at the same data entry, so count^3 leaves are reachable from 3 * count entries.
    private static byte[] SharedDirectories(int count)
    {
        int directorySize = 16 + (8 * count);
        byte[] section = new byte[(3 * directorySize) + 16 + 4];
        for (int level = 0; level < 3; level++)
        {
            int directory = level * directorySize;
            BinaryPrimitives.WriteUInt16LittleEndian(section.AsSpan(directory + 14), (ushort)count);
            for (int index = 0; index < count; index++)
            {
                int entry = directory + 16 + (8 * index);
                BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(entry), (uint)(level == 2 ? index : index + 1));
                uint target = level == 2 ? (uint)(3 * directorySize) : 0x80000000 | (uint)((level + 1) * directorySize);
                BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(entry + 4), target);
            }
        }

        int data = 3 * directorySize;
        BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(data), (uint)(PeFixture.SectionAlignment + data + 16));
        BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(data + 4), 4);
        return section;
    }

    private static byte[] WithDirectoryCount(byte[] file, int count)
    {
        byte[] copy = (byte[])file.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(Headers(copy).PEHeaderStartOffset + Pe32Directories - 4), (uint)count);
        return copy;
    }

    private static PEHeaders Headers(byte[] file) => new(new MemoryStream(file));
}
