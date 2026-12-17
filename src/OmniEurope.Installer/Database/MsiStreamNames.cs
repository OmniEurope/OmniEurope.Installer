using OmniEurope.Installer.Compound;

namespace OmniEurope.Installer.Database;

/// <summary>
/// The stream names of an MSI database. A compound file stream name holds 31 UTF-16 units at most, so Windows
/// Installer packs every pair of characters of the alphabet <c>0-9 A-Z a-z . _</c> into one unit (0x3800 plus the
/// first character's 6-bit value plus the second's shifted by 6) and a trailing single one into 0x4800 plus its value;
/// any other character is kept as it is. The streams of a table (and of the system streams: string pool, string data,
/// <c>_Tables</c>, <c>_Columns</c>) start with the unit U+4840; the binary streams (<c>Table.Key</c>, <c>_Streams</c>
/// entries) are packed without it; the summary information stream keeps its plain name.
/// </summary>
internal static class MsiStreamNames
{
    public const char TablePrefix = '\u4840';
    public const string SummaryInformation = "\u0005SummaryInformation";

    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz._";

    /// <summary>The name of the stream holding the rows of the table (or system table) <paramref name="name"/>.</summary>
    public static string ForTable(string name) => Checked(TablePrefix + Pack(name), name);

    /// <summary>The name of a binary stream, <paramref name="name"/> being the plain name (<c>Icon.MyIcon.exe</c>).</summary>
    public static string ForBinary(string name) => Checked(Pack(name), name);

    /// <summary>Refuses a stream name that does not fit the 31 UTF-16 units of a compound file name once packed.</summary>
    public static string Checked(string packedName, string plainName) =>
        packedName.Length <= CompoundFileWriter.MaxNameLength
            ? packedName
            : throw new ArgumentException($"The stream name '{plainName}' packs to {packedName.Length} units; a compound file name holds {CompoundFileWriter.MaxNameLength}.", nameof(plainName));

    /// <summary>The name <paramref name="name"/> packed two characters to a unit; every character other than the alphabet's stays as is.</summary>
    public static string Pack(string name)
    {
        var packed = new System.Text.StringBuilder(name.Length);
        for (int index = 0; index < name.Length; index++)
        {
            int first = Value(name[index]);
            if (first < 0)
            {
                packed.Append(name[index]);
                continue;
            }

            int second = index + 1 < name.Length ? Value(name[index + 1]) : -1;
            if (second < 0)
            {
                packed.Append((char)(0x4800 + first));
                continue;
            }

            packed.Append((char)(0x3800 + first + (second << 6)));
            index++;
        }

        return packed.ToString();
    }

    private static int Value(char character) => character < 0x80 ? Alphabet.IndexOf(character, StringComparison.Ordinal) : -1;
}
