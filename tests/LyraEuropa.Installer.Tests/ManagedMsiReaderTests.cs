using System.Buffers.Binary;
using System.Globalization;
using LyraEuropa.Installer.Building;
using LyraEuropa.Installer.Compound;
using LyraEuropa.Installer.Database;
using LyraEuropa.Installer.Msi;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// The managed MSI reader (<see cref="ManagedMsiReader"/>) on every platform against the independent decoder, and on
/// Windows against msi.dll itself reading a database msi.dll wrote.
/// </summary>
public sealed class ManagedMsiReaderTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _icon;
    private readonly string _cabinet;

    public ManagedMsiReaderTests()
    {
        _icon = _temp.WriteFile("icon.bin", CompoundFileWriterTests.Bytes(6_000, 1));
        _cabinet = _temp.WriteFile("product.cab", CompoundFileWriterTests.Bytes(20_000, 2));
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Every_table_of_the_sample_database_reads_as_the_independent_decoder_reads_it()
    {
        string path = WriteSample();
        MsiStorageDecoder decoded = new(new CompoundFileReader(File.ReadAllBytes(path)).Streams());

        using FileStream stream = File.OpenRead(path);
        ManagedMsiReader reader = ManagedMsiReader.Open(stream, path);

        foreach (DecodedTable table in decoded.Tables)
        {
            string[] columns = [.. table.Columns.Select(column => column.Name)];
            reader.Select(table.Name, columns).Select(Join).ShouldBe(table.Rows.Select(row => Join(row.Select(Text))), table.Name);
        }

        reader.Select("Property", "Value", "Property").ShouldContain(row => row[0] == "caf\u00e9 \u20ac 100 %" && row[1] == "Zeta");
        reader.Select("File", "FileSize").Select(row => row[0]).ShouldBe(["2000000000", "0", "70000"], ignoreOrder: true);
        reader.Select("Component", "ComponentId", "Condition").Single(row => row[0] is null).ShouldNotBeNull();
        reader.Select("Media", "DiskId").Select(row => row[0]).ShouldBe(["-3", "1", "2"]);
    }

    [Fact]
    public void The_properties_of_a_built_package_are_read_with_the_files_and_their_components()
    {
        string source = _temp.Combine("publish");
        Directory.CreateDirectory(source);
        File.Copy(typeof(ManagedMsiReaderTests).Assembly.Location, Path.Combine(source, "Sample.exe"));
        MsiBuildResult result = MsiPackageBuilder.Build(MsiPackageBuilderTests.Definition(), new MsiBuildRequest(source, "1.2.3", _temp.Combine("app.msi")) { DatabaseEngine = MsiDatabaseEngine.Managed });

        using FileStream stream = File.OpenRead(result.OutputPath);
        ManagedMsiReader reader = ManagedMsiReader.Open(stream, result.OutputPath);

        reader.Select("Property", "Property", "Value").Single(row => row[0] == "ProductVersion")[1].ShouldBe("1.2.3");
        reader.Select("Property", "Property", "Value").Single(row => row[0] == "ProductCode")[1].ShouldBe(MsiNames.Format(result.ProductCode));
        string fileId = MsiNames.Identifier('f', "Sample.exe");
        string component = reader.Select("File", "File", "Component_").Single(row => row[0] == fileId)[1]!;
        reader.Select("Component", "Component", "ComponentId").Single(row => row[0] == component)[1].ShouldNotBeNullOrEmpty();
        reader.Select("File", "File", "Version").Single(row => row[0] == fileId)[1].ShouldNotBeNull();
    }

    [Fact]
    public void A_file_that_is_not_an_msi_database_is_refused_with_its_name()
    {
        string notCompound = _temp.WriteFile("text.msi", "plain text"u8.ToArray());
        string compoundOnly = _temp.WriteFile("other.msi", CompoundFileWriterTests.Write([new CompoundStream("Other", new byte[] { 1, 2, 3 })]));
        string truncated = _temp.WriteFile("short.msi", File.ReadAllBytes(WriteSample())[..2000]);

        foreach (string path in new[] { notCompound, compoundOnly, truncated })
        {
            using FileStream stream = File.OpenRead(path);
            Should.Throw<InvalidDataException>(() => ManagedMsiReader.Open(stream, path)).Message.ShouldContain(Path.GetFileName(path));
        }
    }

    [Fact]
    public void A_missing_table_or_column_is_reported_by_name()
    {
        string path = WriteSample();
        using FileStream stream = File.OpenRead(path);
        ManagedMsiReader reader = ManagedMsiReader.Open(stream, path);

        Should.Throw<InvalidDataException>(() => reader.Select("NoSuchTable", "A")).Message.ShouldContain("NoSuchTable");
        Should.Throw<InvalidDataException>(() => reader.Select("Property", "NoSuchColumn")).Message.ShouldContain("NoSuchColumn");
    }

    [Fact]
    public void The_compound_reader_reads_every_stream_size_class_back_including_a_file_that_needs_the_extended_allocation_table()
    {
        CompoundStream[] streams =
        [
            new("Empty", Array.Empty<byte>()),
            new("Mini63", CompoundFileWriterTests.Bytes(63, 2)),
            new("Mini4095", CompoundFileWriterTests.Bytes(4095, 5)),
            new("Large4096", CompoundFileWriterTests.Bytes(4096, 6)),
            // More than 109 allocation table sectors (about 7 MB) forces the DIFAT.
            new("Huge", CompoundFileWriterTests.Bytes(9 * 1024 * 1024, 8)),
        ];
        using var file = new MemoryStream(CompoundFileWriterTests.Write(streams));

        var reader = new Compound.CompoundFileReader(file, "sample");

        reader.StreamNames.Order(StringComparer.Ordinal).ShouldBe(streams.Select(stream => stream.Name).Order(StringComparer.Ordinal));
        foreach (CompoundStream stream in streams)
        {
            reader.ReadStream(stream.Name).ShouldBe(stream.Data.ToArray(), stream.Name);
        }

        reader.ReadStream("Missing").ShouldBeNull();
    }

    [WindowsFact]
    public void Msi_dll_and_the_managed_reader_read_the_same_rows_of_a_database_msi_dll_wrote()
    {
        string path = _temp.Combine("msi-dll.msi");
        using (MsiDatabase database = MsiDatabase.Create(path))
        {
            database.SetCodepage(1252);
            MsiSampleData.Populate((sql, values) => database.Execute(sql, values), _icon, _cabinet);
            database.Commit();
        }

        using MsiDatabase expected = MsiDatabase.OpenReadOnly(path);
        using FileStream stream = File.OpenRead(path);
        ManagedMsiReader reader = ManagedMsiReader.Open(stream, path);
        foreach (MsiTableDefinition table in MsiSchema.CreateStatements.Select(MsiTableDefinition.Parse))
        {
            string[] columns = [.. table.Columns.Where(column => column.Kind != MsiColumnKind.Object).Select(column => column.Name)];
            string sql = $"SELECT {string.Join(", ", columns.Select(column => $"`{column}`"))} FROM `{table.Name}`";
            ManagedMsiDatabaseWindowsTests.Sorted(reader.Select(table.Name, columns)).ShouldBe(ManagedMsiDatabaseWindowsTests.Sorted(expected.Query(sql)), table.Name);
        }
    }

    [WindowsFact]
    public void A_string_longer_than_65535_bytes_written_by_msi_dll_is_read_with_every_later_string()
    {
        string path = _temp.Combine("long-string.msi");
        string longText = string.Concat(Enumerable.Range(0, 7_000).Select(index => (index % 10_000).ToString("D10", CultureInfo.InvariantCulture)));
        using (MsiDatabase database = MsiDatabase.Create(path))
        {
            database.SetCodepage(1252);
            database.Execute("CREATE TABLE `Note` (`Id` CHAR(72) NOT NULL, `Text` LONGCHAR PRIMARY KEY `Id`)");
            database.Execute("INSERT INTO `Note` (`Id`, `Text`) VALUES (?, ?)", "before", "a short string before");
            database.Execute("INSERT INTO `Note` (`Id`, `Text`) VALUES (?, ?)", "long", longText);
            database.Execute("INSERT INTO `Note` (`Id`, `Text`) VALUES (?, ?)", "after", "a short string after");
            database.Commit();
        }

        byte[] pool;
        using (FileStream raw = File.OpenRead(path))
        {
            pool = new Compound.CompoundFileReader(raw, path).ReadStream(MsiStreamNames.ForTable("_StringPool"))!;
        }

        using MsiDatabase expected = MsiDatabase.OpenReadOnly(path);
        using FileStream stream = File.OpenRead(path);
        ManagedMsiReader reader = ManagedMsiReader.Open(stream, path);

        // msi.dll wrote the long string as a zero-length entry with a reference count followed by its 32-bit length.
        LongEntryLengths(pool).ShouldBe([longText.Length]);
        IReadOnlyList<string?[]> rows = reader.Select("Note", "Id", "Text");
        ManagedMsiDatabaseWindowsTests.Sorted(rows).ShouldBe(ManagedMsiDatabaseWindowsTests.Sorted(expected.Query("SELECT `Id`, `Text` FROM `Note`")));
        rows.Single(row => row[0] == "long")[1].ShouldBe(longText);
        rows.Single(row => row[0] == "after")[1].ShouldBe("a short string after");
    }

    [Fact]
    public void A_long_string_entry_of_a_crafted_pool_takes_one_id_and_keeps_the_later_ids_in_place()
    {
        string longText = new('x', 70_000);
        byte[] file = CraftedDatabase(
            [(1, 1), (2, 1), (4, 1), (0, 1), (70_000 & 0xFFFF, 70_000 >> 16), (0, 0), (5, 1)],
            "TIdText" + longText + "after");
        using var stream = new MemoryStream(file);

        ManagedMsiReader reader = ManagedMsiReader.Open(stream, "crafted.msi");

        string?[] row = reader.Select("T", "Id", "Text").ShouldHaveSingleItem();
        row[0].ShouldBe("after");
        row[1].ShouldBe(longText);
    }

    [Fact]
    public void A_crafted_pool_that_ends_inside_a_long_string_entry_or_overruns_its_data_is_refused()
    {
        string longText = new('x', 70_000);
        byte[][] damaged =
        [
            CraftedDatabase([(1, 1), (2, 1), (4, 1), (0, 1)], "TIdText"),
            CraftedDatabase([(1, 1), (2, 1), (4, 1), (0, 1), (70_000 & 0xFFFF, 70_000 >> 16), (0, 0), (5, 1)], "TIdText" + longText),
            CraftedDatabase([(1, 1), (2, 1), (4, 1), (0, 1), (0xFFFF, 0xFFFF)], "TIdText"),
        ];

        foreach (byte[] file in damaged)
        {
            using var stream = new MemoryStream(file);
            Should.Throw<InvalidDataException>(() => ManagedMsiReader.Open(stream, "crafted.msi")).Message.ShouldContain("string");
        }
    }

    // A database with one table T (Id, Text: string columns) and one row (Id = string 6, Text = string 4), its string
    // pool made of the given raw (length, reference count) entries over the code page 1252 data.
    private static byte[] CraftedDatabase((int Length, int References)[] entries, string data)
    {
        byte[] pool = new byte[4 + (4 * entries.Length)];
        BinaryPrimitives.WriteUInt32LittleEndian(pool, 1252);
        for (int index = 0; index < entries.Length; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(pool.AsSpan(4 + (4 * index)), (ushort)entries[index].Length);
            BinaryPrimitives.WriteUInt16LittleEndian(pool.AsSpan(6 + (4 * index)), (ushort)entries[index].References);
        }

        // _Columns, column by column: Table (string 1 = T, twice), Number (1, 2), Name (strings 2 = Id, 3 = Text),
        // Type (0x0D48, a string of 72 characters, twice); integers have their sign bit flipped.
        ushort[] columns = [1, 1, 0x8001, 0x8002, 2, 3, 0x8D48, 0x8D48];
        ushort[] table = [6, 4];
        return CompoundFileWriterTests.Write(
        [
            new CompoundStream(MsiStreamNames.ForTable("_StringPool"), pool),
            new CompoundStream(MsiStreamNames.ForTable("_StringData"), System.Text.Encoding.Latin1.GetBytes(data)),
            new CompoundStream(MsiStreamNames.ForTable("_Columns"), Words(columns)),
            new CompoundStream(MsiStreamNames.ForTable("T"), Words(table)),
        ]);
    }

    private static byte[] Words(ushort[] words)
    {
        byte[] bytes = new byte[2 * words.Length];
        for (int index = 0; index < words.Length; index++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2 * index), words[index]);
        }

        return bytes;
    }

    // The 32-bit lengths of the long string entries of a raw _StringPool (a zero length with a reference count, then
    // the low and high words of the length).
    private static List<long> LongEntryLengths(byte[] pool)
    {
        var lengths = new List<long>();
        for (int offset = 4; offset + 8 <= pool.Length; offset += 4)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(offset)) == 0 && BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(offset + 2)) != 0)
            {
                lengths.Add(BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(offset + 4)) | ((long)BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(offset + 6)) << 16));
                offset += 4;
            }
        }

        return lengths;
    }

    private string WriteSample()
    {
        var database = new ManagedMsiDatabase(1252);
        MsiSampleData.Populate((sql, values) => database.Execute(sql, values), _icon, _cabinet);
        return _temp.WriteFile("sample.msi", ManagedMsiDatabaseTests.WriteBytes(database));
    }

    private static string? Text(object? value) => value switch
    {
        null => null,
        string text => text,
        bool => "[binary]",
        short number => number.ToString(CultureInfo.InvariantCulture),
        int number => number.ToString(CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"Unexpected cell type {value.GetType().Name}."),
    };

    private static string Join(IEnumerable<string?> row) => string.Join("\u0001", row.Select(value => value ?? "<null>"));
}
