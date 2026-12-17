using System.Text.RegularExpressions;

namespace OmniEurope.Installer.Database;

/// <summary>
/// A table of an MSI database, read from the <c>CREATE TABLE</c> statement the msi.dll writer also executes, so that
/// <see cref="Msi.MsiSchema"/> stays the single definition of the tables. Only the grammar that schema uses is accepted:
/// <c>CHAR(n)</c>, <c>LONGCHAR</c>, <c>SHORT</c>, <c>LONG</c> and <c>OBJECT</c> columns, each optionally
/// <c>NOT NULL</c> then <c>LOCALIZABLE</c>, and a <c>PRIMARY KEY</c> that names the leading columns in order.
/// </summary>
internal sealed partial class MsiTableDefinition
{
    private MsiTableDefinition(string name, IReadOnlyList<MsiColumn> columns)
    {
        Name = name;
        Columns = columns;
        KeyColumns = [.. Enumerable.Range(0, columns.Count).Where(index => columns[index].Key)];
    }

    public string Name { get; }

    public IReadOnlyList<MsiColumn> Columns { get; }

    /// <summary>The indexes of the primary key columns, which are the first columns of the table.</summary>
    public IReadOnlyList<int> KeyColumns { get; }

    /// <exception cref="FormatException">The statement is not a <c>CREATE TABLE</c> of the supported grammar.</exception>
    public static MsiTableDefinition Parse(string sql)
    {
        Match statement = CreateTable().Match(sql);
        if (!statement.Success)
        {
            throw new FormatException($"Not a supported CREATE TABLE statement: {sql}");
        }

        string[] keyNames = [.. statement.Groups["keys"].Value.Split(", ").Select(name => name.Trim('`'))];
        var columns = new List<MsiColumn>();
        foreach (string definition in statement.Groups["columns"].Value.Split(", "))
        {
            Match column = ColumnDefinition().Match(definition);
            if (!column.Success)
            {
                throw new FormatException($"Not a supported column definition '{definition}' in: {sql}");
            }

            columns.Add(ToColumn(column, keyNames, columns.Count));
        }

        string name = statement.Groups["table"].Value;
        if (columns.Select(column => column.Name).Distinct(StringComparer.Ordinal).Count() != columns.Count)
        {
            throw new FormatException($"Table {name} declares a column twice.");
        }

        if (!columns.Take(keyNames.Length).Select(column => column.Name).SequenceEqual(keyNames, StringComparer.Ordinal))
        {
            throw new FormatException($"The primary key of table {name} must name its leading columns, in order.");
        }

        if (columns.Count(column => column.Kind == MsiColumnKind.Object) > 1)
        {
            throw new FormatException($"Table {name} has more than one OBJECT column.");
        }

        return new MsiTableDefinition(name, columns);
    }

    private static MsiColumn ToColumn(Match column, string[] keyNames, int index)
    {
        string name = column.Groups["name"].Value;
        bool isKey = index < keyNames.Length && keyNames[index] == name;
        MsiColumnKind kind = column.Groups["kind"].Value switch
        {
            "SHORT" => MsiColumnKind.Short,
            "LONG" => MsiColumnKind.Long,
            "OBJECT" => MsiColumnKind.Object,
            _ => MsiColumnKind.String,
        };
        int length = column.Groups["length"].Success ? int.Parse(column.Groups["length"].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
        if (length > 255)
        {
            throw new FormatException($"Column {name} is longer than the 255 characters a column type can declare.");
        }

        if (isKey && kind == MsiColumnKind.Object)
        {
            throw new FormatException($"Column {name} is a binary column and cannot belong to the primary key.");
        }

        return new MsiColumn(name, kind, length, !column.Groups["notnull"].Success, column.Groups["localizable"].Success, isKey);
    }

    [GeneratedRegex(@"^CREATE TABLE `(?<table>[^`]+)` \((?<columns>.+) PRIMARY KEY (?<keys>`[^`]+`(?:, `[^`]+`)*)\)$")]
    private static partial Regex CreateTable();

    // [0-9], not \d: a column length is plain ASCII digits.
    [GeneratedRegex(@"^`(?<name>[^`]+)` (?:CHAR\((?<length>[0-9]{1,3})\)|(?<kind>LONGCHAR|SHORT|LONG|OBJECT))(?<notnull> NOT NULL)?(?<localizable> LOCALIZABLE)?$")]
    private static partial Regex ColumnDefinition();
}
