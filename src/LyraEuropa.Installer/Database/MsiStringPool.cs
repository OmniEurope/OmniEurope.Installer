using System.Buffers.Binary;
using System.Text;

namespace LyraEuropa.Installer.Database;

/// <summary>
/// The string pool of an MSI database: every string a table cell holds is stored once, in the database code page,
/// and the cells hold its id (1 and up; 0 is NULL and the empty string). Persisted as <c>_StringPool</c> (the code
/// page, then a length and a reference count per string) and <c>_StringData</c> (the bytes of every string, in id order).
/// </summary>
internal sealed class MsiStringPool
{
    private const uint WideReferences = 0x80000000;
    private const int MaxLength = ushort.MaxValue;

    private readonly int _codepage;
    private readonly Encoding _encoding;
    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
    private readonly List<byte[]> _data = [];
    private readonly List<int> _references = [];

    public MsiStringPool(int codepage)
    {
        _codepage = codepage;
        _encoding = EncodingFor(codepage);
    }

    /// <summary>The number of distinct strings.</summary>
    public int Count => _data.Count;

    /// <summary>Whether a cell needs three bytes to hold a string id (more than 65535 strings).</summary>
    public bool WideIds => Count > ushort.MaxValue;

    /// <summary>The encoding of the pool, which throws on a character the code page does not hold.</summary>
    public static Encoding EncodingFor(int codepage) =>
        CodePagesEncodingProvider.Instance.GetEncoding(codepage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
            ?? throw new ArgumentException($"Code page {codepage} is not available.", nameof(codepage));

    /// <summary>Checks that <paramref name="value"/> can be stored: no NUL, representable in the code page, at most 65535 bytes.</summary>
    public static void Validate(Encoding encoding, string value)
    {
        if (value.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("A string cannot hold a NUL character: Windows Installer would truncate it.", nameof(value));
        }

        int length;
        try
        {
            length = encoding.GetByteCount(value);
        }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException($"'{value}' holds a character outside the {encoding.WebName} code page of the database.", nameof(value), exception);
        }

        if (length > MaxLength)
        {
            throw new ArgumentException($"A string of {length} bytes does not fit the 65535 bytes of a string pool entry.", nameof(value));
        }
    }

    /// <summary>The id of <paramref name="value"/>, added on first use, counting one more reference to it; 0 for NULL or empty.</summary>
    public uint Reference(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return 0;
        }

        if (!_ids.TryGetValue(value, out int id))
        {
            _data.Add(_encoding.GetBytes(value));
            _references.Add(0);
            id = _data.Count;
            _ids.Add(value, id);
        }

        _references[id - 1]++;
        return (uint)id;
    }

    /// <summary>The <c>_StringPool</c> and <c>_StringData</c> streams.</summary>
    public (byte[] Pool, byte[] Data) Serialize()
    {
        byte[] pool = new byte[4 + (4 * Count)];
        BinaryPrimitives.WriteUInt32LittleEndian(pool, (uint)_codepage | (WideIds ? WideReferences : 0));
        for (int index = 0; index < Count; index++)
        {
            if (_references[index] > ushort.MaxValue)
            {
                throw new NotSupportedException($"A string is referenced {_references[index]} times; a string pool entry counts up to 65535.");
            }

            BinaryPrimitives.WriteUInt16LittleEndian(pool.AsSpan(4 + (4 * index)), (ushort)_data[index].Length);
            BinaryPrimitives.WriteUInt16LittleEndian(pool.AsSpan(6 + (4 * index)), (ushort)_references[index]);
        }

        return (pool, [.. _data.SelectMany(bytes => bytes)]);
    }
}
