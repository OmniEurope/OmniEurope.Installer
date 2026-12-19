using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LyraEuropa.Installer.Compound;
using LyraEuropa.Installer.Msi;

namespace LyraEuropa.Installer.Database;

/// <summary>
/// An MSI database written in managed code, with no <c>msi.dll</c> (so it runs on every platform): tables are
/// created and rows inserted through the same two SQL statements the <c>msi.dll</c> writer is given
/// (<c>CREATE TABLE</c> and a parameterized <c>INSERT INTO ... VALUES (?, ...)</c>), then <see cref="Write"/> persists
/// the string pool, the table streams (<c>_Tables</c>, <c>_Columns</c>, one stream per non-empty table, one per binary
/// value and per <c>_Streams</c> entry) and the summary information into a compound file. Values bound to parameters are
/// <see cref="string"/> (the empty string is NULL, as in Windows Installer), <see cref="int"/>, <see cref="short"/>,
/// <see cref="MsiStream"/>, <c>byte[]</c> or <c>null</c>. Like Windows Installer it refuses NULL in a NOT NULL column,
/// an omitted NOT NULL column, a duplicate primary key and a number out of range; unlike it, it also refuses a
/// string it cannot store faithfully (NUL, character outside the code page) instead of truncating it, and a value of
/// another type than its column's.
/// </summary>
internal sealed partial class ManagedMsiDatabase
{
    private const string StreamsTable = "_Streams";
    private static readonly Guid MsiClass = new("000C1084-0000-0000-C000-000000000046");

    private static readonly MsiTableDefinition TablesTable =
        MsiTableDefinition.Parse("CREATE TABLE `_Tables` (`Name` CHAR(64) NOT NULL PRIMARY KEY `Name`)");

    private static readonly MsiTableDefinition ColumnsTable = MsiTableDefinition.Parse(
        "CREATE TABLE `_Columns` (`Table` CHAR(64) NOT NULL, `Number` SHORT NOT NULL, `Name` CHAR(64) NOT NULL, `Type` SHORT NOT NULL PRIMARY KEY `Table`, `Number`)");

    private readonly int _codepage;
    private readonly Encoding _encoding;
    private readonly List<Table> _tables = [];
    private readonly Dictionary<string, Table> _tablesByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _streams = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<uint, object>? _summary;

    /// <param name="codepage">The code page of the database strings (1252 for the packages this repository builds).</param>
    public ManagedMsiDatabase(int codepage)
    {
        _codepage = codepage;
        _encoding = MsiStringPool.EncodingFor(codepage);
    }

    /// <summary>Runs a <c>CREATE TABLE</c> or an <c>INSERT INTO</c> of the grammar <see cref="MsiSchema"/> uses.</summary>
    /// <exception cref="FormatException">The statement is not of that grammar.</exception>
    /// <exception cref="InvalidOperationException">The table is unknown or exists, the key is duplicated or a mandatory value is missing.</exception>
    /// <exception cref="ArgumentException">A value does not fit its column.</exception>
    public void Execute(string sql, params object?[] parameters)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(parameters);
        if (sql.StartsWith("CREATE TABLE ", StringComparison.Ordinal))
        {
            CreateTable(MsiTableDefinition.Parse(sql));
            return;
        }

        Match insert = InsertStatement().Match(sql);
        if (!insert.Success)
        {
            throw new FormatException($"Not a supported statement: {sql}");
        }

        string[] columns = [.. insert.Groups["columns"].Value.Split(", ").Select(name => name.Trim('`'))];
        if (columns.Length != insert.Groups["markers"].Value.Split(", ").Length || columns.Length != parameters.Length)
        {
            throw new FormatException($"The statement names {columns.Length} columns but {parameters.Length} values are bound: {sql}");
        }

        string table = insert.Groups["table"].Value;
        if (table == StreamsTable)
        {
            InsertStream(columns, parameters);
            return;
        }

        Insert(table, columns, parameters);
    }

    /// <summary>Sets the summary information properties (id to <see cref="short"/>, <see cref="int"/>, <see cref="string"/> or <see cref="DateTime"/>).</summary>
    public void SetSummaryInformation(IReadOnlyDictionary<uint, object> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        SummaryInformationStream.Build(properties, _encoding);
        _summary = properties;
    }

    /// <summary>Writes the database to <paramref name="output"/>.</summary>
    public void Write(Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        var pool = new MsiStringPool(_codepage);
        var tableRows = new List<uint[]>();
        var columnRows = new List<uint[]>();
        foreach (Table table in _tables)
        {
            tableRows.Add([pool.Reference(table.Definition.Name)]);
            for (int index = 0; index < table.Definition.Columns.Count; index++)
            {
                MsiColumn column = table.Definition.Columns[index];
                columnRows.Add([pool.Reference(table.Definition.Name), ShortCell(index + 1), pool.Reference(column.Name), ShortCell(column.TypeWord)]);
            }
        }

        var streams = new List<CompoundStream>();
        var persisted = new List<(Table Table, List<uint[]> Rows)>();
        foreach (Table table in _tables)
        {
            persisted.Add((table, [.. table.Rows.Select(row => Cells(pool, table, row, streams))]));
        }

        bool wide = pool.WideIds;
        AddTableStream(streams, TablesTable, tableRows, wide);
        AddTableStream(streams, ColumnsTable, columnRows, wide);
        foreach ((Table table, List<uint[]> rows) in persisted)
        {
            AddTableStream(streams, table.Definition, rows, wide);
        }

        (byte[] poolStream, byte[] dataStream) = pool.Serialize();
        streams.Add(new CompoundStream(MsiStreamNames.ForTable("_StringPool"), poolStream));
        streams.Add(new CompoundStream(MsiStreamNames.ForTable("_StringData"), dataStream));
        streams.AddRange(_streams.Select(pair => new CompoundStream(MsiStreamNames.ForBinary(pair.Key), pair.Value)));
        if (_summary is not null)
        {
            streams.Add(new CompoundStream(MsiStreamNames.SummaryInformation, SummaryInformationStream.Build(_summary, _encoding)));
        }

        CompoundFileWriter.Write(output, streams, MsiClass);
    }

    private static uint ShortCell(int value) => (uint)((value ^ 0x8000) & 0xFFFF);

    private static uint LongCell(int value) => unchecked((uint)value) ^ 0x80000000;

    private void CreateTable(MsiTableDefinition definition)
    {
        if (definition.Name == StreamsTable || _tablesByName.ContainsKey(definition.Name))
        {
            throw new InvalidOperationException($"Table {definition.Name} already exists.");
        }

        _ = MsiStreamNames.ForTable(definition.Name);
        var table = new Table(definition);
        _tables.Add(table);
        _tablesByName.Add(definition.Name, table);
    }

    private void InsertStream(string[] columns, object?[] parameters)
    {
        if (columns.Length != 2 || !columns.Contains("Name") || !columns.Contains("Data"))
        {
            throw new InvalidOperationException("An INSERT into _Streams must give exactly Name and Data.");
        }

        string name = parameters[Array.IndexOf(columns, "Name")] as string
            ?? throw new ArgumentException("The Name of a _Streams row must be a non-empty string.", nameof(parameters));
        MsiStringPool.Validate(_encoding, name);
        _ = MsiStreamNames.ForBinary(name);
        byte[] data = BinaryValue(parameters[Array.IndexOf(columns, "Data")], "Data")
            ?? throw new InvalidOperationException("The Data of a _Streams row cannot be NULL.");
        if (name.Length == 0 || !_streams.TryAdd(name, data))
        {
            throw new InvalidOperationException($"A stream named '{name}' is empty-named or already stored.");
        }
    }

    private void Insert(string tableName, string[] columns, object?[] parameters)
    {
        if (!_tablesByName.TryGetValue(tableName, out Table? table))
        {
            throw new InvalidOperationException($"Table {tableName} does not exist.");
        }

        if (columns.Distinct(StringComparer.Ordinal).Count() != columns.Length)
        {
            throw new InvalidOperationException($"A column is named twice in the INSERT into {tableName}.");
        }

        var row = new Row(new object?[table.Definition.Columns.Count]);
        for (int position = 0; position < columns.Length; position++)
        {
            int index = IndexOf(table.Definition, columns[position]);
            row.Values[index] = Convert(table.Definition.Columns[index], parameters[position], row);
        }

        for (int index = 0; index < table.Definition.Columns.Count; index++)
        {
            if (row.Values[index] is null && !table.Definition.Columns[index].Nullable)
            {
                throw new InvalidOperationException($"Column {table.Definition.Columns[index].Name} of {tableName} cannot be NULL.");
            }
        }

        if (row.Stream is not null)
        {
            _ = MsiStreamNames.ForBinary(BinaryName(table.Definition, row));
        }

        string key = string.Join('\0', table.Definition.KeyColumns.Select(index => System.Convert.ToString(row.Values[index], CultureInfo.InvariantCulture)));
        if (!table.Keys.Add(key))
        {
            throw new InvalidOperationException($"A row of {tableName} with the same primary key already exists.");
        }

        table.Rows.Add(row);
    }

    private static int IndexOf(MsiTableDefinition table, string column)
    {
        for (int index = 0; index < table.Columns.Count; index++)
        {
            if (table.Columns[index].Name == column)
            {
                return index;
            }
        }

        throw new InvalidOperationException($"Table {table.Name} has no column {column}.");
    }

    private object? Convert(MsiColumn column, object? value, Row row)
    {
        if (value is null || value is "")
        {
            return null;
        }

        switch (column.Kind)
        {
            case MsiColumnKind.String when value is string text:
                MsiStringPool.Validate(_encoding, text);
                return text;
            case MsiColumnKind.Short when value is short or int:
                int number = System.Convert.ToInt32(value, CultureInfo.InvariantCulture);
                return number is >= -32767 and <= 32767
                    ? number
                    : throw new ArgumentException($"{number} does not fit the SHORT column {column.Name} (-32767 to 32767).", nameof(value));
            case MsiColumnKind.Long when value is short or int:
                int large = System.Convert.ToInt32(value, CultureInfo.InvariantCulture);
                return large != int.MinValue
                    ? large
                    : throw new ArgumentException($"{large} is the encoding of NULL and cannot be stored in the LONG column {column.Name}.", nameof(value));
            case MsiColumnKind.Object:
                row.Stream = BinaryValue(value, column.Name);
                return true;
            default:
                throw new ArgumentException($"A {value.GetType().Name} cannot be stored in the {column.Kind} column {column.Name}.", nameof(value));
        }
    }

    private static byte[]? BinaryValue(object? value, string column) => value switch
    {
        null => null,
        byte[] bytes => bytes,
        MsiStream stream => File.ReadAllBytes(stream.FilePath),
        _ => throw new ArgumentException($"A {value.GetType().Name} cannot be stored in the binary column {column}.", nameof(value)),
    };

    private uint[] Cells(MsiStringPool pool, Table table, Row row, List<CompoundStream> streams)
    {
        MsiTableDefinition definition = table.Definition;
        uint[] cells = new uint[definition.Columns.Count];
        for (int index = 0; index < cells.Length; index++)
        {
            cells[index] = (definition.Columns[index].Kind, row.Values[index]) switch
            {
                (_, null) => 0,
                (MsiColumnKind.String, string text) => pool.Reference(text),
                (MsiColumnKind.Short, int number) => ShortCell(number),
                (MsiColumnKind.Long, int number) => LongCell(number),
                _ => 1,
            };
        }

        if (row.Stream is not null)
        {
            streams.Add(new CompoundStream(MsiStreamNames.ForBinary(BinaryName(definition, row)), row.Stream));
        }

        return cells;
    }

    private static string BinaryName(MsiTableDefinition definition, Row row) =>
        definition.Name + "." + string.Join('.', definition.KeyColumns.Select(index => System.Convert.ToString(row.Values[index], CultureInfo.InvariantCulture)));

    private static void AddTableStream(List<CompoundStream> streams, MsiTableDefinition definition, List<uint[]> rows, bool wide)
    {
        if (rows.Count > 0)
        {
            streams.Add(new CompoundStream(MsiStreamNames.ForTable(definition.Name), EncodeRows(definition, rows, wide)));
        }
    }

    /// <summary>The rows ordered by their primary key cells, then written column by column: a table stream is column-major.</summary>
    private static byte[] EncodeRows(MsiTableDefinition definition, List<uint[]> rows, bool wide)
    {
        rows.Sort((left, right) =>
        {
            foreach (int index in definition.KeyColumns)
            {
                int order = left[index].CompareTo(right[index]);
                if (order != 0)
                {
                    return order;
                }
            }

            return 0;
        });

        int[] widths = [.. definition.Columns.Select(column => column.Kind switch
        {
            MsiColumnKind.String => wide ? 3 : 2,
            MsiColumnKind.Long => 4,
            _ => 2,
        })];
        byte[] data = new byte[rows.Count * widths.Sum()];
        int offset = 0;
        for (int column = 0; column < widths.Length; column++)
        {
            foreach (uint[] row in rows)
            {
                Span<byte> cell = data.AsSpan(offset, widths[column]);
                for (int position = 0; position < cell.Length; position++)
                {
                    cell[position] = (byte)(row[column] >> (8 * position));
                }

                offset += widths[column];
            }
        }

        return data;
    }

    [GeneratedRegex(@"^INSERT INTO `(?<table>[^`]+)` \((?<columns>`[^`]+`(?:, `[^`]+`)*)\) VALUES \((?<markers>\?(?:, \?)*)\)$")]
    private static partial Regex InsertStatement();

    private sealed class Table(MsiTableDefinition definition)
    {
        public MsiTableDefinition Definition { get; } = definition;

        public List<Row> Rows { get; } = [];

        public HashSet<string> Keys { get; } = new(StringComparer.Ordinal);
    }

    private sealed class Row(object?[] values)
    {
        public object?[] Values { get; } = values;

        public byte[]? Stream { get; set; }
    }
}
