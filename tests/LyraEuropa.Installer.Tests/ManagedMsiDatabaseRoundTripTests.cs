using System.Text.RegularExpressions;
using LyraEuropa.Installer.Database;
using LyraEuropa.Installer.Msi;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// What the managed writer is given is what an independent decoder reads back, on every platform: the strict compound
/// file reader, then <see cref="MsiStorageDecoder"/> (which also refuses rows out of primary key order and wrong
/// string reference counts).
/// </summary>
public sealed partial class ManagedMsiDatabaseRoundTripTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _icon;
    private readonly string _cabinet;

    public ManagedMsiDatabaseRoundTripTests()
    {
        _icon = _temp.WriteFile("icon.bin", CompoundFileWriterTests.Bytes(6_000, 1));
        _cabinet = _temp.WriteFile("product.cab", CompoundFileWriterTests.Bytes(20_000, 2));
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Every_table_row_binary_value_and_summary_property_reads_back_as_it_was_written()
    {
        var database = new ManagedMsiDatabase(1252);
        var log = new List<(string Sql, object?[] Values)>();
        MsiSampleData.Populate(
            (sql, values) =>
            {
                log.Add((sql, values));
                database.Execute(sql, values);
            },
            _icon,
            _cabinet);
        database.SetSummaryInformation(ManagedMsiDatabaseTests.SummaryProperties());

        MsiStorageDecoder decoded = Decode(ManagedMsiDatabaseTests.WriteBytes(database));

        decoded.Codepage.ShouldBe(1252);
        decoded.Tables.Select(table => table.Name).ShouldBe(MsiSchema.CreateStatements.Select(sql => MsiTableDefinition.Parse(sql).Name));
        foreach (DecodedTable table in decoded.Tables)
        {
            Sorted(table.Rows).ShouldBe(Sorted(ExpectedRows(log, table.Name, table.Columns.Count)), table.Name);
        }

        decoded.BinaryStreams["Icon.ProductIcon.exe"].ShouldBe(File.ReadAllBytes(_icon));
        decoded.BinaryStreams["Icon.Another.ico"].ShouldBe(File.ReadAllBytes(_cabinet));
        decoded.BinaryStreams["product.cab"].ShouldBe(File.ReadAllBytes(_cabinet));
        decoded.BinaryStreams.Count.ShouldBe(3);
        decoded.Summary.ShouldNotBeNull();
    }

    [Fact]
    public void Rows_are_stored_in_the_order_of_their_primary_key_cells_not_of_insertion()
    {
        var database = new ManagedMsiDatabase(1252);
        MsiSampleData.Populate((sql, values) => database.Execute(sql, values), _icon, _cabinet);

        MsiStorageDecoder decoded = Decode(ManagedMsiDatabaseTests.WriteBytes(database));

        // DiskId is a SHORT key: -3, 1, 2 although 2 was inserted first; msi.dll stores the same order.
        decoded.Tables.Single(table => table.Name == "Media").Rows.Select(row => (int)row[0]!).ShouldBe([-3, 1, 2]);
    }

    [Fact]
    public void An_empty_table_has_no_stream_and_an_empty_database_still_reads_back()
    {
        var database = new ManagedMsiDatabase(1252);
        database.Execute("CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` LONGCHAR NOT NULL LOCALIZABLE PRIMARY KEY `Property`)");

        byte[] file = ManagedMsiDatabaseTests.WriteBytes(database);
        MsiStorageDecoder decoded = Decode(file);

        decoded.Tables.ShouldHaveSingleItem().Rows.ShouldBeEmpty();
        new CompoundFileReader(file).Streams().Select(stream => stream.Name).ShouldNotContain(MsiStreamNames.ForTable("Property"));
        Decode(ManagedMsiDatabaseTests.WriteBytes(new ManagedMsiDatabase(1252))).Tables.ShouldBeEmpty();
    }

    [Fact]
    public void Writing_twice_gives_the_same_bytes()
    {
        var database = new ManagedMsiDatabase(1252);
        MsiSampleData.Populate((sql, values) => database.Execute(sql, values), _icon, _cabinet);

        ManagedMsiDatabaseTests.WriteBytes(database).ShouldBe(ManagedMsiDatabaseTests.WriteBytes(database));
    }

    [Fact]
    public void More_than_65535_strings_use_three_byte_string_ids_in_every_table()
    {
        var database = new ManagedMsiDatabase(1252);
        database.Execute(MsiSchema.CreateStatements[0]);
        for (int index = 0; index < 70_000; index++)
        {
            database.Execute(MsiSchema.InsertStatement("Property", "Property", "Value"), "P" + index, "V" + index);
        }

        MsiStorageDecoder decoded = Decode(ManagedMsiDatabaseTests.WriteBytes(database));

        DecodedTable property = decoded.Tables.Single();
        property.Rows.Count.ShouldBe(70_000);
        property.Rows.Select(row => (string)row[0]!).ShouldBe(Enumerable.Range(0, 70_000).Select(index => "P" + index), ignoreOrder: true);
        property.Rows.All(row => ((string)row[1]!).Substring(1) == ((string)row[0]!).Substring(1)).ShouldBeTrue();
    }

    [Fact]
    public void A_reference_count_beyond_the_16_bits_of_a_pool_entry_is_refused_not_wrapped()
    {
        var database = new ManagedMsiDatabase(1252);
        database.Execute(MsiSchema.CreateStatements[0]);
        for (int index = 0; index < 66_000; index++)
        {
            database.Execute(MsiSchema.InsertStatement("Property", "Property", "Value"), "P" + index, "same");
        }

        Should.Throw<NotSupportedException>(() => ManagedMsiDatabaseTests.WriteBytes(database)).Message.ShouldContain("65535");
    }

    [Fact]
    public void A_file_value_is_read_when_the_row_is_inserted()
    {
        var database = new ManagedMsiDatabase(1252);
        database.Execute(MsiSchema.CreateStatements.Single(sql => sql.Contains("`Icon`", StringComparison.Ordinal)));
        database.Execute(MsiSchema.InsertStatement("Icon", "Name", "Data"), "I", new MsiStream(_icon));
        File.Delete(_icon);

        Decode(ManagedMsiDatabaseTests.WriteBytes(database)).BinaryStreams["Icon.I"].Length.ShouldBe(6_000);
    }

    private static MsiStorageDecoder Decode(byte[] file) => new(new CompoundFileReader(file).Streams());

    private static List<string> Sorted(IEnumerable<object?[]> rows) =>
        [.. rows.Select(row => string.Join("\u0001", row.Select(value => value is null ? "<null>" : $"{value.GetType().Name}:{value}"))).Order(StringComparer.Ordinal)];

    /// <summary>The rows the statements insert into <paramref name="table"/>, as full rows: omitted columns and empty strings NULL, a file value <c>true</c>.</summary>
    private static List<object?[]> ExpectedRows(List<(string Sql, object?[] Values)> log, string table, int width)
    {
        var rows = new List<object?[]>();
        MsiTableDefinition definition = MsiSchema.CreateStatements.Select(MsiTableDefinition.Parse).Single(candidate => candidate.Name == table);
        foreach ((string sql, object?[] values) in log)
        {
            Match insert = InsertPattern().Match(sql);
            if (!insert.Success || insert.Groups["table"].Value != table)
            {
                continue;
            }

            string[] columns = [.. insert.Groups["columns"].Value.Split(", ").Select(name => name.Trim('`'))];
            object?[] row = new object?[width];
            for (int position = 0; position < columns.Length; position++)
            {
                int index = definition.Columns.Select(column => column.Name).ToList().IndexOf(columns[position]);
                row[index] = values[position] switch
                {
                    "" => null,
                    MsiStream => true,
                    var other => other,
                };
            }

            rows.Add(row);
        }

        return rows;
    }

    [GeneratedRegex(@"^INSERT INTO `(?<table>[^`]+)` \((?<columns>[^)]+)\) VALUES")]
    private static partial Regex InsertPattern();
}
