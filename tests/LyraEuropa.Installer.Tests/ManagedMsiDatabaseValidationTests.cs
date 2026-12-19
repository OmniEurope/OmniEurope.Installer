using LyraEuropa.Installer.Database;
using LyraEuropa.Installer.Msi;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// What the managed writer refuses: the same cases Windows Installer refuses (checked against msi.dll on Windows:
/// NULL in a NOT NULL column, omitted NOT NULL column, duplicate key, number out of range), and the strings msi.dll
/// would silently truncate or corrupt.
/// </summary>
public sealed class ManagedMsiDatabaseValidationTests
{
    private const string Property = "INSERT INTO `Property` (`Property`, `Value`) VALUES (?, ?)";

    private static ManagedMsiDatabase WithSchema()
    {
        var database = new ManagedMsiDatabase(1252);
        foreach (string statement in MsiSchema.CreateStatements)
        {
            database.Execute(statement);
        }

        return database;
    }

    [Fact]
    public void An_empty_string_is_NULL_and_is_refused_in_a_NOT_NULL_column_like_in_msi_dll()
    {
        ManagedMsiDatabase database = WithSchema();

        Should.Throw<InvalidOperationException>(() => database.Execute(Property, "p1", "")).Message.ShouldContain("Value");
        Should.Throw<InvalidOperationException>(() => database.Execute(Property, "p2", null)).Message.ShouldContain("Value");
        Should.Throw<InvalidOperationException>(() => database.Execute(Property, "", "v")).Message.ShouldContain("Property");
        Should.Throw<InvalidOperationException>(() => database.Execute("INSERT INTO `Property` (`Property`) VALUES (?)", "p3")).Message.ShouldContain("Value");
        database.Execute("INSERT INTO `Component` (`Component`, `Directory_`, `Attributes`, `Condition`) VALUES (?, ?, ?, ?)", "c1", "d", 1, "");
    }

    [Fact]
    public void A_duplicate_primary_key_is_refused_and_keys_are_case_sensitive()
    {
        ManagedMsiDatabase database = WithSchema();
        database.Execute(Property, "p1", "a");

        Should.Throw<InvalidOperationException>(() => database.Execute(Property, "p1", "z")).Message.ShouldContain("primary key");
        database.Execute(Property, "P1", "z");
    }

    [Fact]
    public void A_refused_row_leaves_nothing_behind()
    {
        ManagedMsiDatabase database = WithSchema();
        Should.Throw<InvalidOperationException>(() => database.Execute(Property, "p1", null));

        database.Execute(Property, "p1", "now valid");
    }

    [Theory]
    [InlineData(32768)]
    [InlineData(-32768)]
    [InlineData(70000)]
    public void A_short_outside_32767_is_refused(int value)
    {
        ManagedMsiDatabase database = WithSchema();

        Should.Throw<ArgumentException>(() => database.Execute("INSERT INTO `Component` (`Component`, `Directory_`, `Attributes`) VALUES (?, ?, ?)", "c", "d", value))
            .Message.ShouldContain("SHORT");
    }

    [Fact]
    public void A_long_may_not_be_the_encoding_of_NULL()
    {
        ManagedMsiDatabase database = WithSchema();
        const string File = "INSERT INTO `File` (`File`, `Component_`, `FileName`, `FileSize`, `Sequence`) VALUES (?, ?, ?, ?, ?)";

        Should.Throw<ArgumentException>(() => database.Execute(File, "f", "c", "n", int.MinValue, 1)).Message.ShouldContain("LONG");
        database.Execute(File, "g", "c", "n", -5, 1);
        database.Execute(File, "h", "c", "n", int.MaxValue, 1);
    }

    [Theory]
    [InlineData("a\0b", "NUL")]
    [InlineData("Cyrillic \u0416", "code page")]
    [InlineData("Emoji \U0001F600", "code page")]
    public void A_string_the_database_cannot_hold_is_refused_instead_of_truncated(string value, string expected)
    {
        ManagedMsiDatabase database = WithSchema();

        Should.Throw<ArgumentException>(() => database.Execute(Property, "p", value)).Message.ShouldContain(expected);
    }

    [Fact]
    public void A_string_longer_than_a_pool_entry_is_refused()
    {
        ManagedMsiDatabase database = WithSchema();

        Should.Throw<ArgumentException>(() => database.Execute(Property, "p", new string('x', 65536))).Message.ShouldContain("65535");
        database.Execute(Property, "q", new string('x', 65535));
    }

    [Theory]
    [InlineData("Component", "Attributes", "7")]
    [InlineData("Property", "Value", 77)]
    [InlineData("Property", "Value", 1.5)]
    public void A_value_of_another_type_than_its_column_is_refused(string table, string column, object value)
    {
        ManagedMsiDatabase database = WithSchema();
        string sql = table == "Component"
            ? "INSERT INTO `Component` (`Component`, `Directory_`, `Attributes`) VALUES (?, ?, ?)"
            : Property;
        object?[] values = table == "Component" ? ["c", "d", value] : ["p", value];

        Should.Throw<ArgumentException>(() => database.Execute(sql, values)).Message.ShouldContain(column);
    }

    [Fact]
    public void Unknown_tables_columns_statements_and_duplicate_tables_are_refused()
    {
        ManagedMsiDatabase database = WithSchema();

        Should.Throw<InvalidOperationException>(() => database.Execute("INSERT INTO `Nope` (`A`) VALUES (?)", "a")).Message.ShouldContain("Nope");
        Should.Throw<InvalidOperationException>(() => database.Execute("INSERT INTO `Property` (`Property`, `Nope`) VALUES (?, ?)", "a", "b")).Message.ShouldContain("Nope");
        Should.Throw<InvalidOperationException>(() => database.Execute("INSERT INTO `Property` (`Property`, `Property`) VALUES (?, ?)", "a", "b")).Message.ShouldContain("twice");
        Should.Throw<InvalidOperationException>(() => database.Execute(MsiSchema.CreateStatements[0])).Message.ShouldContain("already exists");
        Should.Throw<FormatException>(() => database.Execute("SELECT * FROM `Property`"));
        Should.Throw<FormatException>(() => database.Execute("INSERT INTO `Property` (`Property`, `Value`) VALUES ('a', 'b')"));
        Should.Throw<FormatException>(() => database.Execute(Property, "only one"));
    }

    [Fact]
    public void A_stream_name_that_does_not_fit_a_compound_file_name_is_refused_when_it_is_added()
    {
        ManagedMsiDatabase database = WithSchema();
        string tooLong = new string('x', 63) + ".cab";

        Should.Throw<ArgumentException>(() => database.Execute("INSERT INTO `_Streams` (`Name`, `Data`) VALUES (?, ?)", tooLong, new byte[1])).Message.ShouldContain("31");
        Should.Throw<ArgumentException>(() => database.Execute("INSERT INTO `Icon` (`Name`, `Data`) VALUES (?, ?)", tooLong, new byte[1])).Message.ShouldContain("31");
        database.Execute("INSERT INTO `_Streams` (`Name`, `Data`) VALUES (?, ?)", "ok.cab", new byte[1]);
        Should.Throw<InvalidOperationException>(() => database.Execute("INSERT INTO `_Streams` (`Name`, `Data`) VALUES (?, ?)", "ok.cab", new byte[1])).Message.ShouldContain("already");
        Should.Throw<ArgumentException>(() => database.Execute("INSERT INTO `Icon` (`Name`, `Data`) VALUES (?, ?)", "i", "not binary"));
    }

    [Fact]
    public void The_code_page_must_exist()
    {
        Should.Throw<ArgumentException>(() => new ManagedMsiDatabase(-5));
    }

    [Theory]
    [InlineData("CREATE TABLE `T` (`A` CHAR(72) NOT NULL PRIMARY KEY `A`", "CREATE TABLE")]
    [InlineData("CREATE TABLE `T` (`A` TEXT NOT NULL PRIMARY KEY `A`)", "column definition")]
    [InlineData("CREATE TABLE `T` (`A` CHAR(72) NOT NULL, `A` CHAR(8) PRIMARY KEY `A`)", "twice")]
    [InlineData("CREATE TABLE `T` (`A` CHAR(72) NOT NULL, `B` CHAR(8) PRIMARY KEY `B`)", "leading columns")]
    [InlineData("CREATE TABLE `T` (`A` CHAR(300) NOT NULL PRIMARY KEY `A`)", "255")]
    [InlineData("CREATE TABLE `T` (`A` OBJECT NOT NULL PRIMARY KEY `A`)", "primary key")]
    [InlineData("CREATE TABLE `T` (`K` CHAR(8) NOT NULL, `A` OBJECT, `B` OBJECT PRIMARY KEY `K`)", "more than one")]
    public void A_table_definition_outside_the_supported_grammar_is_refused(string sql, string expected)
    {
        Should.Throw<FormatException>(() => MsiTableDefinition.Parse(sql)).Message.ShouldContain(expected);
    }
}
