using System.Buffers.Binary;
using System.Text;

namespace OmniEurope.Installer.Tests;

/// <summary>A column read back from the <c>_Columns</c> stream of an MSI.</summary>
internal sealed record DecodedColumn(string Name, int TypeWord);

/// <summary>A table read back from its stream: values are string, int, true (a binary value is present) or null.</summary>
internal sealed record DecodedTable(string Name, IReadOnlyList<DecodedColumn> Columns, IReadOnlyList<object?[]> Rows);

/// <summary>
/// An independent reader of the streams of an MSI database (from msi.dll or from the managed writer), written from
/// the format and not from the writer: it unpacks the stream names, reads the string pool, <c>_Tables</c> and
/// <c>_Columns</c>, decodes every table column by column from its type word, and refuses what a database must not
/// contain (rows not ordered by their primary key cells, a reference count that is not the number of references).
/// </summary>
internal sealed class MsiStorageDecoder
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz._";
    private const char TablePrefix = '\u4840';

    private readonly List<string> _strings = [""];
    private readonly List<int> _declared = [0];
    private readonly List<int> _actual = [0];
    private readonly int _refWidth;

    public MsiStorageDecoder(IReadOnlyList<(string Name, byte[] Data)> streams)
    {
        Dictionary<string, byte[]> byName = streams.ToDictionary(stream => stream.Name, stream => stream.Data, StringComparer.Ordinal);
        byte[] pool = byName[TablePrefix + Pack("_StringPool")];
        byte[] data = byName[TablePrefix + Pack("_StringData")];
        uint header = BinaryPrimitives.ReadUInt32LittleEndian(pool);
        Codepage = (int)(header & 0xFFFF);
        _refWidth = (header & 0x80000000) != 0 ? 3 : 2;
        Encoding encoding = CodePagesEncodingProvider.Instance.GetEncoding(Codepage)!;
        int position = 0;
        for (int offset = 4; offset < pool.Length; offset += 4)
        {
            int length = BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(offset));
            _declared.Add(BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(offset + 2)));
            _strings.Add(encoding.GetString(data, position, length));
            _actual.Add(0);
            position += length;
        }

        if (position != data.Length)
        {
            throw new InvalidDataException($"_StringData holds {data.Length} bytes but the pool accounts for {position}.");
        }

        string[] tableNames = [.. Decode(byName, "_Tables", [(0x2D48, "Name")]).Select(row => (string)row[0]!)];
        IReadOnlyList<object?[]> columnRows = Decode(byName, "_Columns", [(0x2D48, "Table"), (0x2502, "Number"), (0x0D48, "Name"), (0x0502, "Type")]);
        var tables = new List<DecodedTable>();
        foreach (string name in tableNames)
        {
            DecodedColumn[] columns = [.. columnRows.Where(row => (string)row[0]! == name).OrderBy(row => (int)row[1]!).Select(row => new DecodedColumn((string)row[2]!, (int)row[3]!))];
            tables.Add(new DecodedTable(name, columns, Decode(byName, name, [.. columns.Select(column => (column.TypeWord, column.Name))])));
        }

        Tables = tables;
        string[] reserved = [TablePrefix + Pack("_StringPool"), TablePrefix + Pack("_StringData"), TablePrefix + Pack("_Tables"), TablePrefix + Pack("_Columns"), "\u0005SummaryInformation"];
        var tableStreams = tables.Select(table => TablePrefix + Pack(table.Name)).ToHashSet(StringComparer.Ordinal);
        BinaryStreams = byName.Where(pair => !reserved.Contains(pair.Key) && !tableStreams.Contains(pair.Key))
            .ToDictionary(pair => Unpack(pair.Key), pair => pair.Value, StringComparer.Ordinal);
        Summary = byName.GetValueOrDefault("\u0005SummaryInformation");
        for (int id = 1; id < _declared.Count; id++)
        {
            if (_actual[id] != _declared[id])
            {
                throw new InvalidDataException($"String '{_strings[id]}' is declared with {_declared[id]} references but {_actual[id]} cells hold it.");
            }
        }
    }

    public int Codepage { get; }

    public IReadOnlyList<DecodedTable> Tables { get; }

    /// <summary>The binary streams (<c>Icon.Name</c>, the <c>_Streams</c> entries) by their unpacked names.</summary>
    public IReadOnlyDictionary<string, byte[]> BinaryStreams { get; }

    public byte[]? Summary { get; }

    /// <summary>Every string with its declared reference count.</summary>
    public IReadOnlyDictionary<string, int> References => Enumerable.Range(1, _strings.Count - 1)
        .Where(id => _declared[id] > 0).ToDictionary(id => _strings[id], id => _declared[id], StringComparer.Ordinal);

    internal static string Pack(string name)
    {
        var packed = new StringBuilder();
        for (int index = 0; index < name.Length; index++)
        {
            int first = Alphabet.IndexOf(name[index], StringComparison.Ordinal);
            int second = first >= 0 && index + 1 < name.Length ? Alphabet.IndexOf(name[index + 1], StringComparison.Ordinal) : -1;
            if (first < 0)
            {
                packed.Append(name[index]);
            }
            else if (second < 0)
            {
                packed.Append((char)(0x4800 + first));
            }
            else
            {
                packed.Append((char)(0x3800 + first + (second << 6)));
                index++;
            }
        }

        return packed.ToString();
    }

    internal static string Unpack(string packed)
    {
        var plain = new StringBuilder();
        foreach (char unit in packed)
        {
            if (unit is >= (char)0x3800 and < (char)0x4800)
            {
                plain.Append(Alphabet[(unit - 0x3800) & 63]).Append(Alphabet[(unit - 0x3800) >> 6]);
            }
            else if (unit is >= (char)0x4800 and < (char)0x4840)
            {
                plain.Append(Alphabet[unit - 0x4800]);
            }
            else
            {
                plain.Append(unit);
            }
        }

        return plain.ToString();
    }

    private IReadOnlyList<object?[]> Decode(Dictionary<string, byte[]> streams, string table, IReadOnlyList<(int TypeWord, string Name)> columns)
    {
        byte[] data = streams.GetValueOrDefault(TablePrefix + Pack(table)) ?? [];
        int[] widths = [.. columns.Select(column => Width(column.TypeWord))];
        int rowWidth = widths.Sum();
        if (rowWidth == 0 || data.Length % rowWidth != 0)
        {
            throw new InvalidDataException($"Table {table}: {data.Length} bytes is not a whole number of {rowWidth}-byte rows.");
        }

        int count = data.Length / rowWidth;
        var cells = new uint[count][];
        for (int row = 0; row < count; row++)
        {
            cells[row] = new uint[columns.Count];
        }

        int offset = 0;
        for (int column = 0; column < widths.Length; column++)
        {
            for (int row = 0; row < count; row++)
            {
                uint value = 0;
                for (int position = 0; position < widths[column]; position++)
                {
                    value |= (uint)data[offset + position] << (8 * position);
                }

                cells[row][column] = value;
                offset += widths[column];
            }
        }

        int[] keys = [.. Enumerable.Range(0, columns.Count).Where(index => (columns[index].TypeWord & 0x2000) != 0)];
        for (int row = 1; row < count; row++)
        {
            int order = 0;
            foreach (int key in keys)
            {
                order = cells[row - 1][key].CompareTo(cells[row][key]);
                if (order != 0)
                {
                    break;
                }
            }

            if (order >= 0)
            {
                throw new InvalidDataException($"Table {table}: row {row} does not follow the previous one in primary key order (or repeats it).");
            }
        }

        return [.. cells.Select(row => Enumerable.Range(0, columns.Count).Select(index => Value(columns[index].TypeWord, row[index])).ToArray())];
    }

    private static int WidthOfNumber(int typeWord) => typeWord & 0xFF;

    private int Width(int typeWord) => IsString(typeWord) ? _refWidth : IsObject(typeWord) ? 2 : WidthOfNumber(typeWord);

    private static bool IsString(int typeWord) => (typeWord & 0x0800) != 0 && (typeWord & 0x0400) != 0;

    private static bool IsObject(int typeWord) => (typeWord & 0x0800) != 0 && (typeWord & 0x0400) == 0;

    private object? Value(int typeWord, uint cell)
    {
        if (IsString(typeWord))
        {
            _actual[(int)cell]++;
            return cell == 0 ? null : _strings[(int)cell];
        }

        if (cell == 0)
        {
            return null;
        }

        if (IsObject(typeWord))
        {
            return true;
        }

        return WidthOfNumber(typeWord) == 2 ? (short)(cell ^ 0x8000) : unchecked((int)(cell ^ 0x80000000));
    }
}
