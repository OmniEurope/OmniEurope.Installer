using System.Globalization;
using OmniEurope.Installer.Building;
using OmniEurope.Installer.Compound;
using OmniEurope.Installer.Database;
using OmniEurope.Installer.Msi;
using Shouldly;

namespace OmniEurope.Installer.Tests;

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
