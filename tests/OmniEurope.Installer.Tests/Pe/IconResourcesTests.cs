using System.Buffers.Binary;
using OmniEurope.Installer.Pe;
using OmniEurope.Installer.Setup;
using Shouldly;

namespace OmniEurope.Installer.Tests.Pe;

/// <summary>The icon copy into the setup host, on synthetic executables (every platform) and against kernel32 (Windows).</summary>
public sealed class IconResourcesTests : IDisposable
{
    private static readonly ResourceId Icon = ResourceId.OfNumber(3);
    private static readonly ResourceId GroupIcon = ResourceId.OfNumber(14);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    /// <summary>A PE file with an icon group named <paramref name="groupName"/> whose images carry ids 10, 11, ... (not 1, 2).</summary>
    internal static string IconExecutable(TempFolder temp, string fileName, ResourceId? groupName = null, int images = 2, bool pe32Plus = true)
    {
        var tree = new ResourceTree();
        byte[] group = new byte[6 + (14 * images)];
        BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(4), (ushort)images);
        for (int index = 0; index < images; index++)
        {
            int entry = 6 + (14 * index);
            group[entry] = (byte)(16 << index);
            group[entry + 1] = (byte)(16 << index);
            BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(entry + 4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(entry + 6), 32);
            BinaryPrimitives.WriteUInt32LittleEndian(group.AsSpan(entry + 8), (uint)(100 + index));
            BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(entry + 12), (ushort)(10 + index));
            tree.Set(Icon, ResourceId.OfNumber((ushort)(10 + index)), 1033, ResourceEntry.FromBytes(PeFixture.Pattern(100 + index, index + 1)));
        }

        tree.Set(GroupIcon, groupName ?? ResourceId.OfNumber(7), 1033, ResourceEntry.FromBytes(group));
        return temp.WriteFile(fileName, PeFixture.Build(pe32Plus, [new FixtureSection(".rsrc", tree.Serialize(PeFixture.SectionAlignment))], resourceSection: 0));
    }

    private string PlainExecutable(string fileName, bool resources)
    {
        var tree = new ResourceTree();
        tree.Set(ResourceId.OfNumber(24), ResourceId.OfNumber(1), 1033, ResourceEntry.FromBytes("<assembly/>"u8.ToArray()));
        tree.Set(Icon, ResourceId.OfNumber(1), 1033, ResourceEntry.FromBytes([1, 2, 3]));
        tree.Set(Icon, ResourceId.OfNumber(2), 1033, ResourceEntry.FromBytes([4, 5, 6]));
        tree.Set(GroupIcon, ResourceId.OfNumber(1), 1033, ResourceEntry.FromBytes(new byte[6 + 14]));
        byte[] file = resources
            ? PeFixture.Standard(pe32Plus: false, tree.Serialize(PeFixture.StandardResourceRva), headerSize: 0x200)
            : PeFixture.Build(pe32Plus: false, [new FixtureSection(".text", PeFixture.Pattern(0x300, 1), 0x60000020)]);
        return _temp.WriteFile(fileName, file);
    }

    [Fact]
    public void The_first_group_is_read_with_its_images_renumbered_from_one()
    {
        string source = IconExecutable(_temp, "source.exe", images: 3);

        (byte[] group, List<(ushort Id, byte[] Data)> icons) = IconResources.ReadFirstGroup(source);

        icons.Select(icon => icon.Id).ShouldBe([(ushort)1, 2, 3]);
        icons.Select(icon => icon.Data.Length).ShouldBe([100, 101, 102]);
        icons[1].Data.ShouldBe(PeFixture.Pattern(101, 2));
        BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(4)).ShouldBe((ushort)3);
        Enumerable.Range(0, 3).Select(index => BinaryPrimitives.ReadUInt16LittleEndian(group.AsSpan(6 + (14 * index) + 12))).ShouldBe([(ushort)1, 2, 3]);
    }

    [Fact]
    public void The_first_group_of_the_directory_is_the_one_read_a_named_group_before_a_numbered_one()
    {
        string source = IconExecutable(_temp, "named.exe", ResourceId.OfText("MAINICON"));

        IconResources.ReadFirstGroup(source).Icons.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Copy_puts_the_icon_in_the_host_replaces_its_old_icons_and_keeps_its_other_resources(bool hostHasResources)
    {
        string source = IconExecutable(_temp, "source.exe");
        string host = PlainExecutable("host.exe", hostHasResources);
        byte[] hostBefore = File.ReadAllBytes(host);

        IconResources.Copy(source, host);

        Dictionary<string, (byte[] Data, uint CodePage)> resources = ResourceDirectoryDecoder.Decode(File.ReadAllBytes(host));
        (byte[] group, List<(ushort Id, byte[] Data)> icons) = IconResources.ReadFirstGroup(source);
        resources["14/1/0"].Data.ShouldBe(group);
        resources["3/1/0"].Data.ShouldBe(icons[0].Data);
        resources["3/2/0"].Data.ShouldBe(icons[1].Data);
        resources.Keys.ShouldNotContain("3/1/1033");
        resources.Keys.ShouldNotContain("14/1/1033");
        if (hostHasResources)
        {
            resources["24/1/1033"].Data.ShouldBe("<assembly/>"u8.ToArray());
            File.ReadAllBytes(host).Length.ShouldBeGreaterThan(hostBefore.Length);
        }

        IconResources.ReadFirstGroup(host).Group.ShouldBe(group);
    }

    [Fact]
    public void An_executable_without_an_icon_or_that_is_not_a_pe_file_is_refused()
    {
        string text = _temp.WriteFile("notes.txt", "not an executable"u8.ToArray());
        string noIcon = _temp.WriteFile("plain.exe", PeFixture.Build(pe32Plus: true, [new FixtureSection(".text", PeFixture.Pattern(0x300, 1), 0x60000020)]));

        Should.Throw<InvalidDataException>(() => IconResources.ReadFirstGroup(text)).Message.ShouldContain("notes.txt");
        Should.Throw<InvalidOperationException>(() => IconResources.ReadFirstGroup(noIcon)).Message.ShouldContain("has no icon");
        Should.Throw<InvalidDataException>(() => IconResources.Copy(IconExecutable(_temp, "source.exe"), text)).Message.ShouldContain("notes.txt");
        Should.Throw<FileNotFoundException>(() => IconResources.Copy(IconExecutable(_temp, "source2.exe"), _temp.Combine("missing.exe")));
    }

    [Fact]
    public void A_group_that_names_a_missing_image_or_is_cut_short_is_refused()
    {
        var tree = new ResourceTree();
        byte[] group = new byte[6 + 14];
        BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(6 + 12), 77);
        tree.Set(GroupIcon, ResourceId.OfNumber(1), 0, ResourceEntry.FromBytes(group));
        string missingImage = _temp.WriteFile("missing-image.exe", PeFixture.Build(pe32Plus: true, [new FixtureSection(".rsrc", tree.Serialize(PeFixture.SectionAlignment))], resourceSection: 0));
        tree.Set(GroupIcon, ResourceId.OfNumber(1), 0, ResourceEntry.FromBytes(new byte[8]));
        string cut = _temp.WriteFile("cut.exe", PeFixture.Build(pe32Plus: true, [new FixtureSection(".rsrc", tree.Serialize(PeFixture.SectionAlignment))], resourceSection: 0));

        Should.Throw<InvalidOperationException>(() => IconResources.ReadFirstGroup(missingImage)).Message.ShouldContain("lacks icon image 77");
        Should.Throw<InvalidOperationException>(() => IconResources.ReadFirstGroup(cut)).Message.ShouldContain("unreadable icon group");
    }

    [WindowsFact]
    public void Kernel32_reads_the_same_icon_from_the_managed_copy_as_from_the_source()
    {
        string source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        string managed = _temp.Combine("host-managed.exe");
        File.Copy(HostPath, managed);

        IconResources.Copy(source, managed);

        // kernel32 (LoadLibraryEx as an image resource) loads the written file, and both readers agree on the source and the result.
        var (expectedGroup, expectedImages) = KernelIconResources.ReadFirstGroup(source);
        var (managedGroup, managedImages) = KernelIconResources.ReadFirstGroup(managed);
        managedGroup.ShouldBe(expectedGroup);
        managedImages.Select(image => image.Data).ShouldBe(expectedImages.Select(image => image.Data));
        IconResources.ReadFirstGroup(source).Group.ShouldBe(expectedGroup);
    }

    [WindowsFact]
    public void The_managed_copy_and_the_former_kernel32_copy_leave_the_same_icon_in_the_real_setup_host()
    {
        string source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        string managed = _temp.Combine("host-managed.exe");
        string kernel = _temp.Combine("host-kernel.exe");
        File.Copy(HostPath, managed);
        File.Copy(HostPath, kernel);

        IconResources.Copy(source, managed);
        KernelIconResources.Copy(source, kernel);

        var (kernelGroup, kernelImages) = KernelIconResources.ReadFirstGroup(kernel);
        var (managedGroup, managedImages) = KernelIconResources.ReadFirstGroup(managed);
        managedGroup.ShouldBe(kernelGroup);
        managedImages.Select(image => image.Data).ShouldBe(kernelImages.Select(image => image.Data));
        // The other resources of the host (its manifest, its version) are the same in both results.
        Dictionary<string, string> managedOthers = Others(managed);
        managedOthers.ShouldBe(Others(kernel));
        managedOthers.Keys.ShouldContain(key => key.StartsWith("24/", StringComparison.Ordinal));
        // The managed code keeps the headers consistent for the framework's parser as well.
        using var stream = File.OpenRead(managed);
        new System.Reflection.PortableExecutable.PEHeaders(stream).SectionHeaders.Last().Name.ShouldBe(".rsrc");
    }

    private static string HostPath => typeof(IconResourcesTests).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "SetupHost").Value!;

    // The data of every resource but the icons. The code page is left out: the former kernel32 path stamps 1252 on what it
    // rewrites, the managed code keeps the one the file had.
    private static Dictionary<string, string> Others(string path) =>
        ResourceDirectoryDecoder.Decode(File.ReadAllBytes(path))
            .Where(pair => !pair.Key.StartsWith("3/", StringComparison.Ordinal) && !pair.Key.StartsWith("14/", StringComparison.Ordinal))
            .ToDictionary(pair => pair.Key, pair => Convert.ToHexString(pair.Value.Data));
}
