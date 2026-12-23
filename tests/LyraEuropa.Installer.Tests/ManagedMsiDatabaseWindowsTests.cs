using LyraEuropa.Installer.Database;
using LyraEuropa.Installer.Msi;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// msi.dll itself reads the databases the managed writer produces: the same statements are run against both writers
/// and the two files are compared through msi.dll's own queries, through the independent decoder (table by table,
/// column by column, string reference counts included) and, for the summary information, byte for byte.
/// </summary>
public sealed class ManagedMsiDatabaseWindowsTests : IDisposable
{
    private readonly MsiSampleFiles _sample = new();
    private readonly string _byMsiDll;
    private readonly string _byManagedWriter;

    public ManagedMsiDatabaseWindowsTests()
    {
        _byMsiDll = _sample.Temp.Combine("msi-dll.msi");
        _byManagedWriter = _sample.Temp.Combine("managed.msi");
    }

    public void Dispose() => _sample.Dispose();

    [WindowsFact]
    public void msi_dll_reads_every_table_binary_value_and_summary_property_of_a_managed_database_like_its_own()
    {
        BuildBoth();

        using MsiDatabase expected = MsiDatabase.OpenReadOnly(_byMsiDll);
        using MsiDatabase actual = MsiDatabase.OpenReadOnly(_byManagedWriter);

        foreach (MsiTableDefinition table in Schema())
        {
            string columns = string.Join(", ", table.Columns.Where(column => column.Kind != MsiColumnKind.Object).Select(column => $"`{column.Name}`"));
            string sql = $"SELECT {columns} FROM `{table.Name}`";
            Sorted(actual.Query(sql)).ShouldBe(Sorted(expected.Query(sql)), table.Name);
        }

        Sorted(actual.Query("SELECT `Name` FROM `_Tables`")).ShouldBe(Sorted(expected.Query("SELECT `Name` FROM `_Tables`")));
        Sorted(actual.Query("SELECT `Table`, `Number`, `Name`, `Type` FROM `_Columns`")).ShouldBe(Sorted(expected.Query("SELECT `Table`, `Number`, `Name`, `Type` FROM `_Columns`")));
        foreach (string icon in new[] { "ProductIcon.exe", "Another.ico" })
        {
            actual.ReadStream("SELECT `Data` FROM `Icon` WHERE `Name` = ?", icon).ShouldBe(expected.ReadStream("SELECT `Data` FROM `Icon` WHERE `Name` = ?", icon), icon);
        }

        actual.ReadStream("SELECT `Data` FROM `_Streams` WHERE `Name` = ?", "product.cab").ShouldBe(File.ReadAllBytes(_sample.Cabinet));
        foreach (uint property in new uint[] { 1, 2, 12, 14, 19 })
        {
            actual.GetSummaryProperty(property).ShouldBe(expected.GetSummaryProperty(property), $"summary property {property}");
        }

        actual.GetSummaryProperty(2).ShouldBe("Title");
    }

    [WindowsFact]
    public void The_streams_of_a_managed_database_hold_the_same_tables_columns_values_and_string_counts_as_msi_dlls()
    {
        BuildBoth();

        MsiStorageDecoder expected = Decode(_byMsiDll);
        MsiStorageDecoder actual = Decode(_byManagedWriter);

        actual.Codepage.ShouldBe(expected.Codepage);
        ShouldHoldTheSame(actual, expected);
    }

    [WindowsFact]
    public void msi_dll_reads_a_database_whose_string_ids_need_three_bytes()
    {
        ManagedMsiDatabase database = MsiSampleData.Properties(70_000, index => "V" + index);

        using (FileStream output = File.Create(_byManagedWriter))
        {
            database.Write(output);
        }

        using MsiDatabase msi = MsiDatabase.OpenReadOnly(_byManagedWriter);
        msi.Query("SELECT `Property` FROM `Property`").Count.ShouldBe(70_000);
        msi.Query("SELECT `Value` FROM `Property` WHERE `Property` = ?", "P69999").ShouldHaveSingleItem()[0].ShouldBe("V69999");
        msi.Query("SELECT `Value` FROM `Property` WHERE `Property` = ?", "P0").ShouldHaveSingleItem()[0].ShouldBe("V0");
    }

    private static IReadOnlyList<MsiTableDefinition> Schema() => [.. MsiSchema.CreateStatements.Select(MsiTableDefinition.Parse)];

    private static MsiStorageDecoder Decode(string path) => new(WindowsStorage.Read(path).Streams);

    internal static List<string> Sorted(IEnumerable<string?[]> rows) =>
        [.. rows.Select(row => string.Join("\u0001", row.Select(value => value ?? "<null>"))).Order(StringComparer.Ordinal)];

    /// <summary>The same tables, columns, rows, binary streams, summary information and string reference counts.</summary>
    internal static void ShouldHoldTheSame(MsiStorageDecoder actual, MsiStorageDecoder expected)
    {
        actual.Tables.Select(table => table.Name).Order(StringComparer.Ordinal).ShouldBe(expected.Tables.Select(table => table.Name).Order(StringComparer.Ordinal));
        foreach (DecodedTable table in expected.Tables)
        {
            DecodedTable other = actual.Tables.Single(candidate => candidate.Name == table.Name);
            other.Columns.ShouldBe(table.Columns, table.Name);
            Rows(other).ShouldBe(Rows(table), table.Name);
        }

        actual.BinaryStreams.Keys.Order(StringComparer.Ordinal).ShouldBe(expected.BinaryStreams.Keys.Order(StringComparer.Ordinal));
        foreach ((string name, byte[] data) in expected.BinaryStreams)
        {
            actual.BinaryStreams[name].ShouldBe(data, name);
        }

        actual.Summary.ShouldBe(expected.Summary);
        actual.References.ShouldBe(expected.References, ignoreOrder: true);
    }

    private static List<string> Rows(DecodedTable table) =>
        [.. table.Rows.Select(row => string.Join("\u0001", row.Select(value => value is null ? "<null>" : $"{value.GetType().Name}:{value}"))).Order(StringComparer.Ordinal)];

    private void BuildBoth()
    {
        using (MsiDatabase database = MsiDatabase.Create(_byMsiDll))
        {
            database.SetCodepage(1252);
            MsiSampleData.Populate((sql, values) => database.Execute(sql, values), _sample.Icon, _sample.Cabinet);
            database.SetSummaryInformation(ManagedMsiDatabaseTests.SummaryProperties().ToDictionary(pair => pair.Key, pair => pair.Value));
            database.Commit();
        }

        var managed = new ManagedMsiDatabase(1252);
        MsiSampleData.Populate((sql, values) => managed.Execute(sql, values), _sample.Icon, _sample.Cabinet);
        managed.SetSummaryInformation(ManagedMsiDatabaseTests.SummaryProperties());
        using FileStream output = File.Create(_byManagedWriter);
        managed.Write(output);
    }
}
