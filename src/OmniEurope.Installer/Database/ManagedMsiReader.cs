using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OmniEurope.Installer.Compound;

namespace OmniEurope.Installer.Database;

/// <summary>
/// Reads the tables of an MSI database (from msi.dll or from the managed writer) without Windows Installer, so a
/// package can be examined on any operating system. It decodes the string pool, <c>_Columns</c> and the column-major
/// rows of a table from the type words of its columns, and returns every cell as its text (a number in invariant
/// form, an absent value as null).
/// </summary>
internal sealed class ManagedMsiReader
{
    private const int StringKind = 0x0800 | 0x0400;
    private const int ObjectKind = 0x0800;
    private const int KindMask = 0x0800 | 0x0400;
    private const uint WideReferences = 0x80000000;
    private const int ShortWidth = 2;

    private readonly CompoundFileReader _file;
    private readonly string _description;
    private readonly List<string> _strings = [string.Empty];
    private readonly int _referenceWidth;

    private ManagedMsiReader(CompoundFileReader file, string description)
    {
        _file = file;
        _description = description;
        byte[] pool = file.ReadStream(MsiStreamNames.ForTable("_StringPool")) ?? throw Damaged("it has no string pool");
        byte[] data = file.ReadStream(MsiStreamNames.ForTable("_StringData")) ?? throw Damaged("it has no string data");
        if (pool.Length < 4)
        {
            throw Damaged("its string pool is empty");
        }

        uint header = BinaryPrimitives.ReadUInt32LittleEndian(pool);
        _referenceWidth = (header & WideReferences) != 0 ? 3 : 2;
        ReadStrings(pool, data, MsiStringPool.EncodingFor((int)(header & 0xFFFF)));
    }

    // _StringPool holds, after its header, one 4-byte entry per string id: the byte length of the string, then its
    // reference count (both 16 bits). A string of 65536 bytes or more takes two entries for one id: the first has a
    // length of 0 and the reference count, the second holds the low then the high 16 bits of the 32-bit length. An entry
    // with a length of 0 and no reference is an unused id. This is the layout of msi_load_string_table and
    // msi_save_string_table in dlls/msi/string.c of Wine (the same code is in libmsi/string.c of msitools), and what
    // msi.dll writes (see the long string test of ManagedMsiReaderTests).
    private void ReadStrings(byte[] pool, byte[] data, Encoding encoding)
    {
        long position = 0;
        int offset = 4;
        while (offset + 4 <= pool.Length)
        {
            long length = BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(offset));
            int references = BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(offset + 2));
            offset += 4;
            if (length == 0 && references != 0)
            {
                if (offset + 4 > pool.Length)
                {
                    throw Damaged("its string pool ends inside the entry of a long string");
                }

                length = BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(offset)) | ((long)BinaryPrimitives.ReadUInt16LittleEndian(pool.AsSpan(offset + 2)) << 16);
                offset += 4;
            }

            if (position + length > data.Length)
            {
                throw Damaged("its string data is shorter than its string pool says");
            }

            _strings.Add(encoding.GetString(data, (int)position, (int)length));
            position += length;
        }
    }

    /// <summary>Opens the database in <paramref name="stream"/>.</summary>
    /// <exception cref="InvalidDataException">The stream is not an MSI database.</exception>
    public static ManagedMsiReader Open(Stream stream, string description) => new(new CompoundFileReader(stream, description), description);

    /// <summary>The rows of <paramref name="table"/> restricted to <paramref name="columns"/>, in that order, each cell as text or null.</summary>
    /// <exception cref="InvalidDataException">The table lacks one of the columns, or its stream is damaged.</exception>
    public IReadOnlyList<string?[]> Select(string table, params string[] columns)
    {
        IReadOnlyList<(string Name, int TypeWord)> definition = ColumnsOf(table);
        int[] wanted = [.. columns.Select(name => IndexOf(definition, table, name))];
        return [.. Decode(table, [.. definition.Select(column => column.TypeWord)]).Select(row => wanted.Select(index => row[index]).ToArray())];
    }

    private List<(string Name, int TypeWord)> ColumnsOf(string table)
    {
        // _Columns: Table (string), Number (short), Name (string), Type (short).
        List<string?[]> rows = Decode("_Columns", [0x2D48, 0x2502, 0x0D48, 0x0502]);
        List<(string Name, int TypeWord)> columns = [.. rows
            .Where(row => row[0] == table)
            .OrderBy(row => int.Parse(row[1]!, CultureInfo.InvariantCulture))
            .Select(row => (row[2]!, int.Parse(row[3]!, CultureInfo.InvariantCulture) & 0xFFFF))];
        return columns.Count > 0 ? columns : throw Damaged($"it has no table {table}");
    }

    // The rows are stored column by column: every row's first cell, then every row's second cell, and so on.
    private List<string?[]> Decode(string table, int[] typeWords)
    {
        byte[] data = _file.ReadStream(MsiStreamNames.ForTable(table)) ?? [];
        int[] widths = [.. typeWords.Select(Width)];
        int rowWidth = widths.Sum();
        if (rowWidth == 0 || data.Length % rowWidth != 0)
        {
            throw Damaged($"table {table} is not a whole number of rows");
        }

        int count = data.Length / rowWidth;
        List<string?[]> rows = [.. Enumerable.Range(0, count).Select(_ => new string?[typeWords.Length])];
        int offset = 0;
        for (int column = 0; column < widths.Length; column++)
        {
            for (int row = 0; row < count; row++)
            {
                rows[row][column] = Text(typeWords[column], Cell(data, offset, widths[column]));
                offset += widths[column];
            }
        }

        return rows;
    }

    private int Width(int typeWord) => (typeWord & KindMask) == StringKind ? _referenceWidth : (typeWord & KindMask) == ObjectKind ? ShortWidth : typeWord & 0xFF;

    private string? Text(int typeWord, uint cell)
    {
        if ((typeWord & KindMask) == StringKind)
        {
            return cell == 0 ? null : cell < _strings.Count ? _strings[(int)cell] : throw Damaged("a cell refers to a string that is not in the pool");
        }

        if (cell == 0)
        {
            return null;
        }

        if ((typeWord & KindMask) == ObjectKind)
        {
            return "[binary]";
        }

        // Integers are stored with their sign bit flipped, so that 0 stays NULL.
        int value = (typeWord & 0xFF) == ShortWidth ? (short)(cell ^ 0x8000) : unchecked((int)(cell ^ 0x80000000));
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private static uint Cell(byte[] data, int offset, int width)
    {
        uint value = 0;
        for (int position = 0; position < width; position++)
        {
            value |= (uint)data[offset + position] << (8 * position);
        }

        return value;
    }

    private int IndexOf(IReadOnlyList<(string Name, int TypeWord)> definition, string table, string column)
    {
        for (int index = 0; index < definition.Count; index++)
        {
            if (definition[index].Name == column)
            {
                return index;
            }
        }

        throw Damaged($"table {table} has no column {column}");
    }

    private InvalidDataException Damaged(string reason) => new($"{_description} is not a readable MSI database: {reason}.");
}
