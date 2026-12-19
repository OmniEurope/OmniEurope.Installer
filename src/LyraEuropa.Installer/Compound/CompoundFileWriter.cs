using System.Buffers.Binary;
using static LyraEuropa.Installer.Compound.CompoundFormat;

namespace LyraEuropa.Installer.Compound;

/// <summary>
/// Writes a Microsoft compound file (the structured storage container an MSI database is made of, MS-CFB version 3,
/// 512-byte sectors) holding flat streams under its root storage, in managed code: no <c>msi.dll</c> and no
/// <c>ole32.dll</c>, so it runs on every platform. Streams of 4096 bytes or more use regular sectors, smaller ones the
/// mini stream (64-byte sectors).
/// </summary>
internal static class CompoundFileWriter
{
    /// <summary>Writes <paramref name="streams"/> under a root storage of class <paramref name="rootClass"/>.</summary>
    public static void Write(Stream output, IReadOnlyList<CompoundStream> streams, Guid rootClass)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(streams);
        CompoundStream[] sorted = Sorted(streams);
        CompoundLayout layout = CompoundLayout.Plan(sorted);
        output.Write(Header(layout));
        foreach (byte[] sector in layout.Sectors(rootClass))
        {
            output.Write(sector);
        }
    }

    /// <summary>The order of the directory tree: shorter names first, then ordinal comparison of the upper-cased names.</summary>
    internal static int CompareNames(string left, string right) =>
        left.Length != right.Length ? left.Length.CompareTo(right.Length)
            : string.CompareOrdinal(left.ToUpperInvariant(), right.ToUpperInvariant());

    private static CompoundStream[] Sorted(IReadOnlyList<CompoundStream> streams)
    {
        foreach (CompoundStream stream in streams)
        {
            if (stream.Name.Length is 0 or > MaxNameLength || stream.Name.IndexOfAny(['/', '\\', ':', '!']) >= 0)
            {
                throw new ArgumentException($"'{stream.Name}' is not a valid stream name (1 to {MaxNameLength} characters, none of / \\ : !).", nameof(streams));
            }
        }

        CompoundStream[] sorted = [.. streams];
        Array.Sort(sorted, (a, b) => CompareNames(a.Name, b.Name));
        for (int index = 1; index < sorted.Length; index++)
        {
            if (CompareNames(sorted[index - 1].Name, sorted[index].Name) == 0)
            {
                throw new ArgumentException($"The stream name '{sorted[index].Name}' is used twice (names are compared ignoring case).", nameof(streams));
            }
        }

        return sorted;
    }

    private static byte[] Header(CompoundLayout layout)
    {
        byte[] header = new byte[SectorSize];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(header, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24), 0x003E);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), 0xFFFE);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(30), 9);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), 6);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), (uint)layout.FatSectorCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), (uint)layout.DirectoryStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(56), MiniStreamCutoff);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60), layout.MiniFatSectorCount == 0 ? EndOfChain : (uint)layout.MiniFatStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(64), (uint)layout.MiniFatSectorCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(68), layout.DifatSectorCount == 0 ? EndOfChain : (uint)layout.DifatStart);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(72), (uint)layout.DifatSectorCount);
        for (int index = 0; index < HeaderFatEntries; index++)
        {
            uint value = index < layout.FatSectorCount ? (uint)(layout.FatStart + index) : FreeSector;
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76 + (4 * index)), value);
        }

        return header;
    }
}
