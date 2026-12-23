using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using LyraEuropa.Installer.Pe;
using Shouldly;

namespace LyraEuropa.Installer.Tests.Pe;

/// <summary>
/// The managed PE resource reader and writer, on synthetic PE files (so on every operating system) and checked by an
/// independent decoder and by the framework's own PE header parser.
/// </summary>
public sealed class PeResourceTests
{
    private static readonly ResourceId Icon = ResourceId.OfNumber(3);
    private static readonly ResourceId Manifest = ResourceId.OfNumber(24);

    internal static ResourceTree SampleTree()
    {
        var tree = new ResourceTree();
        tree.Set(Manifest, ResourceId.OfNumber(1), 1033, ResourceEntry.FromBytes("<assembly/>"u8.ToArray(), 1252));
        tree.Set(Icon, ResourceId.OfNumber(2), 0, ResourceEntry.FromBytes(PeFixture.Pattern(700, 5)));
        tree.Set(Icon, ResourceId.OfNumber(1), 0, ResourceEntry.FromBytes(PeFixture.Pattern(5, 9)));
        tree.Set(Icon, ResourceId.OfNumber(1), 1036, ResourceEntry.FromBytes(PeFixture.Pattern(33, 2)));
        tree.Set(ResourceId.OfText("CUSTOM"), ResourceId.OfText("hello"), 0, ResourceEntry.FromBytes([1, 2, 3], 65001));
        return tree;
    }

    [Fact]
    public void A_serialized_tree_reads_back_through_an_independent_decoder_named_entries_first()
    {
        // The fixture puts .rsrc at RVA 0x1000, and a data entry holds a real RVA, so the tree is serialized for that address.
        byte[] file = PeFixture.Build(pe32Plus: false, [new FixtureSection(".rsrc", SampleTree().Serialize(PeFixture.SectionAlignment))], resourceSection: 0);
        Dictionary<string, (byte[] Data, uint CodePage)> decoded = ResourceDirectoryDecoder.Decode(file);

        decoded.Keys.ShouldBe(["CUSTOM/hello/0", "3/1/0", "3/1/1036", "3/2/0", "24/1/1033"], ignoreOrder: true);
        decoded["3/1/0"].Data.ShouldBe(PeFixture.Pattern(5, 9));
        decoded["3/1/1036"].Data.ShouldBe(PeFixture.Pattern(33, 2));
        decoded["3/2/0"].Data.ShouldBe(PeFixture.Pattern(700, 5));
        decoded["24/1/1033"].CodePage.ShouldBe(1252u);
        decoded["CUSTOM/hello/0"].CodePage.ShouldBe(65001u);
        // The first directory entry of the root is the named one: named entries come before numbered ones.
        int root = 0x400;
        BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(root + 12)).ShouldBe((ushort)1);
        BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(root + 14)).ShouldBe((ushort)2);
        BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(root + 16)).ShouldBeGreaterThan(0x80000000);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_reader_returns_what_the_independent_decoder_sees(bool pe32Plus)
    {
        byte[] file = PeFixture.Build(pe32Plus, [new FixtureSection(".rsrc", SampleTree().Serialize(PeFixture.SectionAlignment))], resourceSection: 0);

        ResourceTree tree = PeResourceReader.Read(new MemoryStream(file), "fixture");

        Dictionary<string, (byte[] Data, uint CodePage)> decoded = ResourceDirectoryDecoder.Decode(file);
        Describe(tree).ShouldBe(Describe(decoded));
        tree.Names(Icon).Select(name => name.ToString()).ShouldBe(["1", "2"]);
        tree.Languages(Icon, ResourceId.OfNumber(1)).ShouldBe([0, 1036]);
        tree.Find(Icon, ResourceId.OfNumber(1), 1036)!.Data.ShouldBe(PeFixture.Pattern(33, 2));
        tree.Find(Icon, ResourceId.OfNumber(1), 1049)!.Data.ShouldBe(PeFixture.Pattern(5, 9));
        tree.Find(Icon, ResourceId.OfNumber(9)).ShouldBeNull();
        tree.Find(ResourceId.OfNumber(99), ResourceId.OfNumber(1)).ShouldBeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_resource_section_that_is_not_last_is_retired_and_a_new_one_is_appended(bool pe32Plus)
    {
        byte[] file = PeFixture.Standard(pe32Plus, OldResources(), overlay: [9, 9, 9, 9]);
        (byte[] result, PEHeaders before, PEHeaders after) = Rewrite(file);

        after.SectionHeaders.Select(section => section.Name).ShouldBe([".text", ".rsrc0", ".reloc", ".rsrc"]);
        SectionHeader created = after.SectionHeaders[3];
        created.VirtualAddress.ShouldBe(before.SectionHeaders[2].VirtualAddress + PeFixture.SectionAlignment);
        created.PointerToRawData.ShouldBe(before.SectionHeaders[2].PointerToRawData + before.SectionHeaders[2].SizeOfRawData);
        (created.SizeOfRawData % PeFixture.FileAlignment).ShouldBe(0);
        result.Length.ShouldBe(created.PointerToRawData + created.SizeOfRawData);
        after.PEHeader!.ResourceTableDirectory.RelativeVirtualAddress.ShouldBe(created.VirtualAddress);
        after.PEHeader.ResourceTableDirectory.Size.ShouldBe(created.VirtualSize);
        after.PEHeader.SizeOfImage.ShouldBe(created.VirtualAddress + PeFixture.SectionAlignment);
        after.PEHeader.CheckSum.ShouldBe(0u);
        after.PEHeader.SizeOfHeaders.ShouldBe(before.PEHeader!.SizeOfHeaders);

        // The retired section is emptied, the others are untouched, the trailing bytes are gone.
        result.AsSpan(after.SectionHeaders[1].PointerToRawData, after.SectionHeaders[1].SizeOfRawData).ToArray().ShouldAllBe(value => value == 0);
        SectionBytes(result, after, 0).ShouldBe(SectionBytes(file, before, 0));
        SectionBytes(result, after, 2).ShouldBe(SectionBytes(file, before, 2));
        Describe(ResourceDirectoryDecoder.Decode(result)).ShouldBe(Describe(SampleTree()));
    }

    [Fact]
    public void A_resource_section_that_is_last_is_rewritten_in_place_and_may_grow()
    {
        byte[] file = PeFixture.Build(pe32Plus: false,
            [new FixtureSection(".text", PeFixture.Pattern(0x300, 1), 0x60000020), new FixtureSection(".rsrc", OldResources())],
            resourceSection: 1, overlay: [1, 2, 3]);
        (byte[] result, PEHeaders before, PEHeaders after) = Rewrite(file);

        after.SectionHeaders.Select(section => section.Name).ShouldBe([".text", ".rsrc"]);
        after.SectionHeaders[1].VirtualAddress.ShouldBe(before.SectionHeaders[1].VirtualAddress);
        after.SectionHeaders[1].PointerToRawData.ShouldBe(before.SectionHeaders[1].PointerToRawData);
        result.Length.ShouldBe(after.SectionHeaders[1].PointerToRawData + after.SectionHeaders[1].SizeOfRawData);
        after.PEHeader!.SizeOfImage.ShouldBe(after.SectionHeaders[1].VirtualAddress + PeFixture.SectionAlignment * (int)Math.Ceiling(after.SectionHeaders[1].VirtualSize / (double)PeFixture.SectionAlignment));
        Describe(ResourceDirectoryDecoder.Decode(result)).ShouldBe(Describe(SampleTree()));
        SectionBytes(result, after, 0).ShouldBe(SectionBytes(file, before, 0));
    }

    [Fact]
    public void A_file_without_resources_gets_a_resource_section()
    {
        byte[] file = PeFixture.Build(pe32Plus: true, [new FixtureSection(".text", PeFixture.Pattern(0x300, 1), 0x60000020)]);

        byte[] result = PeResourceWriter.Replace(file, SampleTree(), "fixture");

        Headers(result).SectionHeaders.Select(section => section.Name).ShouldBe([".text", ".rsrc"]);
        Describe(ResourceDirectoryDecoder.Decode(result)).ShouldBe(Describe(SampleTree()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Headers_without_room_for_another_section_grow_by_one_file_alignment_and_every_file_offset_follows(bool pe32Plus)
    {
        byte[] file = PeFixture.Standard(pe32Plus, OldResources(), headerSize: 0x200, withDebugEntry: true);
        PEHeaders before = Headers(file);
        before.SectionHeaders.Length.ShouldBe(3);

        byte[] result = PeResourceWriter.Replace(file, SampleTree(), "fixture");

        PEHeaders after = Headers(result);
        after.PEHeader!.SizeOfHeaders.ShouldBe(before.PEHeader!.SizeOfHeaders + PeFixture.FileAlignment);
        for (int index = 0; index < 3; index++)
        {
            after.SectionHeaders[index].PointerToRawData.ShouldBe(before.SectionHeaders[index].PointerToRawData + PeFixture.FileAlignment);
            after.SectionHeaders[index].VirtualAddress.ShouldBe(before.SectionHeaders[index].VirtualAddress);
        }

        // The first section is the same bytes except the debug entry's raw data pointer.
        WithoutPointer(SectionBytes(result, after, 0)).ShouldBe(WithoutPointer(SectionBytes(file, before, 0)));
        // The debug entry's raw data pointer still designates the marker bytes of the first section.
        int text = after.SectionHeaders[0].PointerToRawData;
        uint pointer = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(text + 24));
        pointer.ShouldBe((uint)(text + PeFixture.DebugMarkerOffset));
        result.AsSpan((int)pointer, 8).ToArray().ShouldBe(file.AsSpan(before.SectionHeaders[0].PointerToRawData + PeFixture.DebugMarkerOffset, 8).ToArray());
        Describe(ResourceDirectoryDecoder.Decode(result)).ShouldBe(Describe(SampleTree()));
    }

    [Fact]
    public void A_certificate_table_is_cleared_because_the_signature_no_longer_holds()
    {
        byte[] file = PeFixture.Standard(pe32Plus: false, OldResources(), overlay: PeFixture.Pattern(64, 4));
        PEHeaders before = Headers(file);
        int directories = before.PEHeaderStartOffset + 96;
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directories + 32), (uint)(file.Length - 64));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(directories + 36), 64);

        byte[] result = PeResourceWriter.Replace(file, SampleTree(), "fixture");

        PEHeaders after = Headers(result);
        after.PEHeader!.CertificateTableDirectory.Size.ShouldBe(0);
        after.PEHeader.CertificateTableDirectory.RelativeVirtualAddress.ShouldBe(0);
    }

    [Fact]
    public void Something_that_is_not_a_pe_file_is_refused_with_its_name()
    {
        byte[] notPe = "plain text, not an executable"u8.ToArray();

        Should.Throw<InvalidDataException>(() => PeResourceReader.Read(new MemoryStream(notPe), "notes.txt")).Message.ShouldContain("notes.txt");
        Should.Throw<InvalidDataException>(() => PeResourceWriter.Replace(notPe, new ResourceTree(), "notes.txt")).Message.ShouldContain("notes.txt");
        Should.Throw<InvalidDataException>(() => PeResourceReader.Read(new MemoryStream([0x4D, 0x5A, 0, 0]), "short.exe")).Message.ShouldContain("short.exe");
    }

    [Fact]
    public void A_damaged_resource_directory_is_refused_not_followed_out_of_bounds()
    {
        byte[] section = SampleTree().Serialize(PeFixture.SectionAlignment);
        byte[] file = PeFixture.Build(pe32Plus: false, [new FixtureSection(".rsrc", section)], resourceSection: 0);
        // A directory entry that claims 60000 children runs past the section.
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x400 + 14), 60000);

        Should.Throw<InvalidDataException>(() => PeResourceReader.Read(new MemoryStream(file), "damaged.exe")).Message.ShouldContain("damaged.exe");
    }

    [Fact]
    public void Resource_ids_order_named_entries_first_without_case_then_numbers()
    {
        ResourceId[] ordered = [ResourceId.OfNumber(9), ResourceId.OfText("b"), ResourceId.OfNumber(2), ResourceId.OfText("A")];

        ordered.Order().Select(id => id.ToString()).ShouldBe(["A", "b", "2", "9"]);
        ResourceId.OfText("x").IsText.ShouldBeTrue();
        ResourceId.OfNumber(0).IsText.ShouldBeFalse();
    }

    private static byte[] OldResources()
    {
        var tree = new ResourceTree();
        tree.Set(Manifest, ResourceId.OfNumber(1), 0, ResourceEntry.FromBytes("<old/>"u8.ToArray()));
        tree.Set(Icon, ResourceId.OfNumber(1), 0, ResourceEntry.FromBytes(PeFixture.Pattern(40, 7)));
        return tree.Serialize(PeFixture.StandardResourceRva);
    }

    // The sample tree written into the file, with the headers before and after.
    private static (byte[] Result, PEHeaders Before, PEHeaders After) Rewrite(byte[] file)
    {
        PEHeaders before = Headers(file);
        byte[] result = PeResourceWriter.Replace(file, SampleTree(), "fixture");
        return (result, before, Headers(result));
    }

    private static PEHeaders Headers(byte[] file) => new(new MemoryStream(file));

    private static byte[] SectionBytes(byte[] file, PEHeaders headers, int index) =>
        file.AsSpan(headers.SectionHeaders[index].PointerToRawData, headers.SectionHeaders[index].SizeOfRawData).ToArray();

    private static byte[] WithoutPointer(byte[] section)
    {
        byte[] copy = (byte[])section.Clone();
        copy.AsSpan(24, 4).Clear();
        return copy;
    }

    internal static Dictionary<string, string> Describe(Dictionary<string, (byte[] Data, uint CodePage)> decoded) =>
        decoded.ToDictionary(pair => pair.Key, pair => $"{pair.Value.CodePage}:{Convert.ToHexString(pair.Value.Data)}");

    internal static Dictionary<string, string> Describe(ResourceTree tree)
    {
        var flat = new Dictionary<string, string>();
        foreach (ResourceId type in tree.Types)
        {
            foreach (ResourceId name in tree.Names(type))
            {
                foreach (ushort language in tree.Languages(type, name))
                {
                    ResourceEntry entry = tree.Find(type, name, language)!;
                    flat[$"{type}/{name}/{language}"] = $"{entry.CodePage}:{Convert.ToHexString(entry.Data)}";
                }
            }
        }

        return flat;
    }
}
