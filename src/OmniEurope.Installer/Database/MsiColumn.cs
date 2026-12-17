namespace OmniEurope.Installer.Database;

/// <summary>The storage class of a column of an MSI table.</summary>
internal enum MsiColumnKind
{
    /// <summary><c>CHAR(n)</c> and <c>LONGCHAR</c>: a string of the database code page, stored as an id of the string pool.</summary>
    String,

    /// <summary><c>SHORT</c>: -32767 to 32767 (a 16-bit integer, the value -32768 being the encoding of NULL).</summary>
    Short,

    /// <summary><c>LONG</c>: -2147483647 to 2147483647 (the value -2147483648 being the encoding of NULL).</summary>
    Long,

    /// <summary><c>OBJECT</c>: binary data kept in a stream of its own, named after the table and the key of the row.</summary>
    Object,
}

/// <summary>A column of an MSI table and its <c>_Columns</c> type word.</summary>
/// <param name="Name">The column name.</param>
/// <param name="Kind">The storage class.</param>
/// <param name="Length">The declared length of a <c>CHAR(n)</c> column, 0 for every other column (<c>LONGCHAR</c> included).</param>
/// <param name="Nullable">Whether the column accepts NULL.</param>
/// <param name="Localizable">Whether the column holds text meant for translation.</param>
/// <param name="Key">Whether the column belongs to the primary key.</param>
internal sealed record MsiColumn(string Name, MsiColumnKind Kind, int Length, bool Nullable, bool Localizable, bool Key)
{
    private const int KeyFlag = 0x2000;
    private const int NullableFlag = 0x1000;
    private const int LocalizableFlag = 0x0200;

    /// <summary>
    /// The logical type of the column as Windows Installer stores it in the <c>Type</c> column of <c>_Columns</c>
    /// (itself a SHORT column, so persisted with 0x8000 added): the kind and size bits, then the key, nullable and
    /// localizable flags. The kind bits (string 0x0D00, short 0x0500, long 0x0100, object 0x0900) and the size are
    /// those msi.dll writes for the same definitions.
    /// </summary>
    public int TypeWord
    {
        get
        {
            int word = Kind switch
            {
                MsiColumnKind.String => 0x0D00 | Length,
                MsiColumnKind.Short => 0x0502,
                MsiColumnKind.Long => 0x0104,
                _ => 0x0900,
            };
            return word | (Key ? KeyFlag : 0) | (Nullable ? NullableFlag : 0) | (Localizable ? LocalizableFlag : 0);
        }
    }
}
