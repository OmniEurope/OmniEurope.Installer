using System.Buffers.Binary;
using System.Text;

namespace OmniEurope.Installer.Database;

/// <summary>
/// The <c>\005SummaryInformation</c> stream of an MSI: an OLE property set (MS-OLEPS) with one section of the
/// summary information format id, holding SHORT, LONG, string (in the database code page) and FILETIME properties
/// (the types msi.dll writes), properties sorted by id, each padded to four bytes.
/// </summary>
internal static class SummaryInformationStream
{
    private const ushort VtI2 = 2;
    private const ushort VtI4 = 3;
    private const ushort VtLpstr = 30;
    private const ushort VtFiletime = 64;
    private const int SectionStart = 0x30;
    private static readonly Guid FormatId = new("F29F85E0-4FF9-1068-AB91-08002B27B3D9");

    public static byte[] Build(IReadOnlyDictionary<uint, object> properties, Encoding encoding)
    {
        var values = new List<(uint Id, byte[] Data)>();
        foreach ((uint id, object value) in properties.OrderBy(pair => pair.Key))
        {
            values.Add((id, Encode(id, value, encoding)));
        }

        int sectionSize = 8 + (8 * values.Count) + values.Sum(value => value.Data.Length);
        byte[] stream = new byte[SectionStart + sectionSize];
        BinaryPrimitives.WriteUInt16LittleEndian(stream, 0xFFFE);
        BinaryPrimitives.WriteUInt32LittleEndian(stream.AsSpan(4), 0x00020206);
        BinaryPrimitives.WriteUInt32LittleEndian(stream.AsSpan(24), 1);
        FormatId.TryWriteBytes(stream.AsSpan(28));
        BinaryPrimitives.WriteUInt32LittleEndian(stream.AsSpan(44), SectionStart);
        BinaryPrimitives.WriteUInt32LittleEndian(stream.AsSpan(SectionStart), (uint)sectionSize);
        BinaryPrimitives.WriteUInt32LittleEndian(stream.AsSpan(SectionStart + 4), (uint)values.Count);
        int offset = 8 + (8 * values.Count);
        for (int index = 0; index < values.Count; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(stream.AsSpan(SectionStart + 8 + (8 * index)), values[index].Id);
            BinaryPrimitives.WriteUInt32LittleEndian(stream.AsSpan(SectionStart + 12 + (8 * index)), (uint)offset);
            values[index].Data.CopyTo(stream, SectionStart + offset);
            offset += values[index].Data.Length;
        }

        return stream;
    }

    private static byte[] Encode(uint id, object value, Encoding encoding)
    {
        switch (value)
        {
            case short number:
                return Typed(VtI2, 4, data => BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)number));
            case int number:
                return Typed(VtI4, 4, data => BinaryPrimitives.WriteInt32LittleEndian(data, number));
            case DateTime time:
                return Typed(VtFiletime, 8, data => BinaryPrimitives.WriteInt64LittleEndian(data, time.ToFileTimeUtc()));
            case string text:
                MsiStringPool.Validate(encoding, text);
                byte[] bytes = encoding.GetBytes(text);
                int length = bytes.Length + 1;
                return Typed(VtLpstr, 4 + ((length + 3) & ~3), data =>
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)length);
                    bytes.CopyTo(data[4..]);
                });
            default:
                throw new ArgumentException($"Unsupported summary value type {value.GetType().Name} for property {id}.", nameof(value));
        }
    }

    private static byte[] Typed(ushort type, int size, Action<Span<byte>> write)
    {
        byte[] data = new byte[4 + size];
        BinaryPrimitives.WriteUInt32LittleEndian(data, type);
        write(data.AsSpan(4));
        return data;
    }
}
