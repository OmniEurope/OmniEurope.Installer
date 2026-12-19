using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using LyraEuropa.Installer.Pe;
using Shouldly;

namespace LyraEuropa.Installer.Tests.Pe;

/// <summary>The managed reader of the VERSIONINFO resource, on built resources (every platform) and against FileVersionInfo (Windows).</summary>
public sealed class VersionResourceTests : IDisposable
{
    private static readonly ResourceId VersionType = ResourceId.OfNumber(16);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void The_numeric_version_comes_from_the_fixed_information_when_the_file_version_string_is_there()
    {
        byte[] resource = VersionBlob(fixedVersion: (6, 1, 7600, 16385), fileVersion: "6.1.7600.16385 (win7_rtm.090713-1255)");

        VersionResource.ParseFileVersion(resource).ShouldBe("6.1.7600.16385");
    }

    [Fact]
    public void The_string_tables_and_their_languages_do_not_decide_the_version()
    {
        byte[] resource = VersionBlob((1, 2, 3, 4), "1.2.3.4", otherStrings: [("CompanyName", "LyraEuropa"), ("ProductName", "Sample")], tables: 2);

        VersionResource.ParseFileVersion(resource).ShouldBe("1.2.3.4");
    }

    [Fact]
    public void A_version_resource_without_a_file_version_string_still_versions_the_file_like_FileVersionInfo_does()
    {
        VersionResource.ParseFileVersion(VersionBlob((1, 2, 3, 4), fileVersion: null, otherStrings: [("ProductName", "Sample")])).ShouldBe("1.2.3.4");
        VersionResource.ParseFileVersion(VersionBlob((1, 2, 3, 4), fileVersion: null, withStringInfo: false)).ShouldBe("1.2.3.4");
    }

    [Theory]
    [InlineData(new[] { 1031, 1033 }, "2.0.0.0")]
    [InlineData(new[] { 0, 1033 }, "1.0.0.0")]
    [InlineData(new[] { 1031, 1036 }, "8.0.0.0")]
    [InlineData(new[] { 1049, 2052 }, "6.0.0.0")]
    public void A_version_resource_in_several_languages_is_read_neutral_first_then_english_then_the_first_language(int[] languages, string expected)
    {
        string path = _temp.WriteFile("languages.dll", MultiLanguageFile(languages));

        VersionResource.ReadFileVersion(path).ShouldBe(expected);
    }

    // FileVersionInfo on crafted files: string tables in other languages than the translation, no file version string,
    // an empty one, no string information at all, several version resource languages. The managed reader must agree
    // except, for several languages, when one of them is an interface language of this machine other than English
    // (Windows prefers those; the managed rule does not depend on the machine, see VersionResource).
    [WindowsFact]
    public void It_agrees_with_FileVersionInfo_on_crafted_string_tables_and_language_variants()
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["german-table-english-translation"] = SingleResourceFile(VersionBlob((1, 2, 3, 4), "1.2.3.4", tableKey: "040704B0")),
            ["german-table-german-translation"] = SingleResourceFile(VersionBlob((1, 2, 3, 4), "1.2.3.4", tableKey: "040704B0", translation: [7, 4, 0xB0, 4])),
            ["no-translation"] = SingleResourceFile(VersionBlob((1, 2, 3, 4), "1.2.3.4", tableKey: "040904E4", defaultTranslation: false)),
            ["no-file-version-string"] = SingleResourceFile(VersionBlob((1, 2, 3, 4), fileVersion: null, otherStrings: [("ProductName", "Sample")])),
            ["empty-file-version-string"] = SingleResourceFile(VersionBlob((1, 2, 3, 4), string.Empty)),
            ["no-string-information"] = SingleResourceFile(VersionBlob((1, 2, 3, 4), fileVersion: null, withStringInfo: false)),
            ["no-fixed-information"] = SingleResourceFile(VersionBlob(fixedVersion: null, "9.9")),
        };
        int[][] languageSets = [[1031, 1033], [0, 1033], [1031, 1036], [1049, 2052], [1041], [2057, 1033]];
        var machineLanguages = new HashSet<int> { CultureInfo.CurrentUICulture.LCID, CultureInfo.InstalledUICulture.LCID };
        machineLanguages.Remove(1033);
        int compared = 0;
        foreach (int[] languages in languageSets.Where(set => set.Length == 1 || !set.Any(machineLanguages.Contains)))
        {
            files[$"languages-{string.Join('-', languages)}"] = MultiLanguageFile(languages);
            compared += languages.Length > 1 ? 1 : 0;
        }

        var differences = new List<string>();
        foreach ((string name, byte[] bytes) in files)
        {
            string path = _temp.WriteFile(name + ".dll", bytes);
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
            string? expected = info.FileVersion is null ? null : $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
            string? actual = VersionResource.ReadFileVersion(path);
            if (actual != expected)
            {
                differences.Add($"{name}: managed {actual ?? "null"}, FileVersionInfo {expected ?? "null"}");
            }
        }

        compared.ShouldBeGreaterThanOrEqualTo(2);
        differences.ShouldBeEmpty();
    }

    [Fact]
    public void A_file_version_string_without_fixed_information_reads_as_zero_like_the_framework_does_on_windows()
    {
        VersionResource.ParseFileVersion(VersionBlob(fixedVersion: null, fileVersion: "9.9")).ShouldBe("0.0.0.0");
    }

    [Fact]
    public void A_damaged_or_foreign_resource_reads_as_unversioned_never_as_a_crash()
    {
        byte[] valid = VersionBlob((1, 2, 3, 4), "1.2.3.4");

        VersionResource.ParseFileVersion([]).ShouldBeNull();
        VersionResource.ParseFileVersion(valid[..20]).ShouldBeNull();
        VersionResource.ParseFileVersion(Encoding.ASCII.GetBytes("this is not a version resource at all")).ShouldBeNull();
        byte[] wrongLength = (byte[])valid.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(wrongLength, (ushort)(valid.Length + 100));
        VersionResource.ParseFileVersion(wrongLength).ShouldBeNull();
        byte[] foreign = (byte[])valid.Clone();
        foreign[6] = (byte)'X';
        VersionResource.ParseFileVersion(foreign).ShouldBeNull();
    }

    [Fact]
    public void A_text_value_length_counted_in_bytes_instead_of_characters_is_tolerated()
    {
        byte[] resource = VersionBlob((1, 2, 3, 4), "1.2.3.4", valueLengthInBytes: true);

        VersionResource.ParseFileVersion(resource).ShouldBe("1.2.3.4");
    }

    [Fact]
    public void The_version_of_a_pe_file_is_read_from_its_resources_and_other_files_are_unversioned()
    {
        var tree = new ResourceTree();
        tree.Set(VersionType, ResourceId.OfNumber(1), 1033, ResourceEntry.FromBytes(VersionBlob((3, 4, 5, 6), "3.4.5.6")));
        string versioned = _temp.WriteFile("versioned.dll", PeFixture.Build(pe32Plus: true, [new FixtureSection(".rsrc", tree.Serialize(PeFixture.SectionAlignment))], resourceSection: 0));
        string plain = _temp.WriteFile("plain.dll", PeFixture.Build(pe32Plus: true, [new FixtureSection(".text", PeFixture.Pattern(0x200, 1), 0x60000020)]));
        string text = _temp.WriteFile("readme.txt", "hello"u8.ToArray());
        string empty = _temp.WriteFile("empty.bin", []);

        VersionResource.ReadFileVersion(versioned).ShouldBe("3.4.5.6");
        VersionResource.ReadFileVersion(plain).ShouldBeNull();
        VersionResource.ReadFileVersion(text).ShouldBeNull();
        VersionResource.ReadFileVersion(empty).ShouldBeNull();
    }

    [Fact]
    public void A_real_compiled_assembly_reads_the_version_it_was_given_on_every_platform()
    {
        string path = typeof(VersionResourceTests).Assembly.Location;
        string expected = typeof(VersionResourceTests).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()!.Version;

        string? actual = VersionResource.ReadFileVersion(path);

        actual.ShouldNotBeNull();
        Version.Parse(actual).ShouldBe(Version.Parse(expected));
        VersionResource.ReadFileVersion(typeof(object).Assembly.Location).ShouldNotBeNull();
    }

    // FileVersionInfo asks Windows for the version resource, and Windows reports 6.2 for the files it owns (System32) to a
    // process that does not declare Windows 10 support in a manifest, which a test host does not: the comparison uses the
    // native and managed files of the .NET runtime, which Windows does not touch.
    [WindowsFact]
    public void It_agrees_with_FileVersionInfo_on_the_native_and_managed_files_of_the_runtime()
    {
        string runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        string[] candidates =
        [
            .. Directory.EnumerateFiles(runtime, "*.dll").Order(StringComparer.Ordinal),
            .. Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll").Order(StringComparer.Ordinal),
            .. Directory.EnumerateFiles(AppContext.BaseDirectory, "*.exe").Order(StringComparer.Ordinal),
        ];

        var differences = new List<string>();
        int versioned = 0;
        foreach (string path in candidates)
        {
            FileVersionInfo info;
            try
            {
                info = FileVersionInfo.GetVersionInfo(path);
            }
            catch (FileNotFoundException)
            {
                continue;
            }

            string? expected = info.FileVersion is null ? null : $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
            string? actual = VersionResource.ReadFileVersion(path);
            versioned += expected is null ? 0 : 1;
            if (actual != expected)
            {
                differences.Add($"{path}: managed {actual ?? "null"}, FileVersionInfo {expected ?? "null"}");
            }
        }

        versioned.ShouldBeGreaterThan(100);
        candidates.ShouldContain(path => path.EndsWith("coreclr.dll", StringComparison.OrdinalIgnoreCase));
        differences.ShouldBeEmpty();
    }

    private static byte[] SingleResourceFile(byte[] versionResource)
    {
        var tree = new ResourceTree();
        tree.Set(VersionType, ResourceId.OfNumber(1), 1033, ResourceEntry.FromBytes(versionResource));
        return PeFixture.Build(pe32Plus: true, [new FixtureSection(".rsrc", tree.Serialize(PeFixture.SectionAlignment))], resourceSection: 0);
    }

    // One version resource per language, the major version telling them apart: neutral 1, English (United States) 2,
    // French 3, Japanese 4, English (United Kingdom) 5, Russian 6, Chinese 7, German 8.
    private static byte[] MultiLanguageFile(int[] languages)
    {
        var majors = new Dictionary<int, int> { [0] = 1, [1033] = 2, [1036] = 3, [1041] = 4, [2057] = 5, [1049] = 6, [2052] = 7, [1031] = 8 };
        var tree = new ResourceTree();
        foreach (int language in languages)
        {
            tree.Set(VersionType, ResourceId.OfNumber(1), (ushort)language, ResourceEntry.FromBytes(VersionBlob((majors[language], 0, 0, 0), "x")));
        }

        return PeFixture.Build(pe32Plus: true, [new FixtureSection(".rsrc", tree.Serialize(PeFixture.SectionAlignment))], resourceSection: 0);
    }

    // A VS_VERSION_INFO resource built from the format: blocks of (length, value length, type, key, padding, value, padding, children).
    private static byte[] VersionBlob((int A, int B, int C, int D)? fixedVersion, string? fileVersion, (string Key, string Value)[]? otherStrings = null,
        bool withStringInfo = true, int tables = 1, bool valueLengthInBytes = false, string tableKey = "040904B0", byte[]? translation = null, bool defaultTranslation = true)
    {
        var children = new List<byte[]>();
        if (withStringInfo)
        {
            var tableBlocks = new List<byte[]>();
            for (int table = 0; table < tables; table++)
            {
                var strings = new List<byte[]>();
                foreach ((string key, string value) in otherStrings ?? [])
                {
                    strings.Add(Block(key, Encoding.Unicode.GetBytes(value + "\0"), text: true, valueLengthInBytes));
                }

                if (fileVersion is not null && table == tables - 1)
                {
                    strings.Add(Block("FileVersion", Encoding.Unicode.GetBytes(fileVersion + "\0"), text: true, valueLengthInBytes));
                }

                tableBlocks.Add(Block(table == 0 ? tableKey : "000004B0", [], text: true, valueLengthInBytes: false, [.. strings]));
            }

            children.Add(Block("StringFileInfo", [], text: true, valueLengthInBytes: false, [.. tableBlocks]));
        }

        if (translation is not null || defaultTranslation)
        {
            children.Add(Block("VarFileInfo", [], text: true, valueLengthInBytes: false, Block("Translation", translation ?? [9, 4, 0xB0, 4], text: false, valueLengthInBytes: false)));
        }

        byte[] fixedInfo = new byte[52];
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo, 0xFEEF04BD);
        BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(4), 0x10000);
        if (fixedVersion is { } version)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(8), (uint)((version.A << 16) | version.B));
            BinaryPrimitives.WriteUInt32LittleEndian(fixedInfo.AsSpan(12), (uint)((version.C << 16) | version.D));
        }

        return Block("VS_VERSION_INFO", fixedInfo, text: false, valueLengthInBytes: false, [.. children]);
    }

    private static byte[] Block(string key, byte[] value, bool text, bool valueLengthInBytes, params byte[][] children)
    {
        using var stream = new MemoryStream();
        stream.Write(new byte[6]);
        stream.Write(Encoding.Unicode.GetBytes(key + "\0"));
        Pad(stream);
        stream.Write(value);
        foreach (byte[] child in children)
        {
            Pad(stream);
            stream.Write(child);
        }

        byte[] block = stream.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(block, (ushort)block.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(2), (ushort)(text && !valueLengthInBytes ? value.Length / 2 : value.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(4), text ? (ushort)1 : (ushort)0);
        return block;
    }

    private static void Pad(MemoryStream stream)
    {
        while (stream.Length % 4 != 0)
        {
            stream.WriteByte(0);
        }
    }
}
