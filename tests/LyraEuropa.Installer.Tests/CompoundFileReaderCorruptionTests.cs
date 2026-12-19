using System.Buffers.Binary;
using System.Text;
using LyraEuropa.Installer.Compound;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>
/// The compound file reader on damaged files: a valid version 3 file (512-byte sectors) is written, then one structure
/// is broken. Every damage must end in an <see cref="InvalidDataException"/>, never an out-of-memory, overflow or
/// index error, nor an endless loop.
/// </summary>
public sealed class CompoundFileReaderCorruptionTests
{
    private const int Sector = 512;
    private const int SizeField = 120;
    private const int StartField = 116;
    private const uint Free = 0xFFFFFFFF;

    public static TheoryData<string> Damages => [.. Corruptions.Keys];

    private static readonly Dictionary<string, Action<byte[]>> Corruptions = new(StringComparer.Ordinal)
    {
        ["a stream size beyond any allocation"] = file => SetEntry64(file, "Large", SizeField, long.MaxValue),
        ["a stream size larger than its chain"] = file => SetEntry64(file, "Large", SizeField, 3 * 8192),
        ["a negative stream size"] = file => SetEntry64(file, "Large", SizeField, -5),
        ["a stream starting outside the file"] = file => SetEntry32(file, "Large", StartField, 0x00FFFFFF),
        ["a stream starting on a special sector id"] = file => SetEntry32(file, "Large", StartField, 0xFFFFFFFC),
        ["a FAT chain that loops"] = file => SetFat(file, Entry32(file, "Large", StartField), Entry32(file, "Large", StartField)),
        ["a FAT chain that leaves the file"] = file => SetFat(file, Entry32(file, "Large", StartField), 0x00FFFFF0),
        ["a mini FAT chain that loops"] = file => SetMiniFat(file, Entry32(file, "Mini", StartField), Entry32(file, "Mini", StartField)),
        ["a mini FAT chain that leaves the mini stream"] = file => SetMiniFat(file, Entry32(file, "Mini", StartField), 5000),
        ["a mini stream size larger than its chain"] = file => SetEntry64(file, "Root Entry", SizeField, 0x7FFFFFFF),
        ["a header FAT slot listed twice"] = file => Write32(file, 80, Read32(file, 76)),
        ["a header FAT slot outside the file"] = file => Write32(file, 80, 0x7FFFFFFF),
        ["a directory starting outside the file"] = file => Write32(file, 48, 0x10000),
        ["a DIFAT chain that loops"] = MakeDifatLoop,
        ["a DIFAT chain that leaves the file"] = file =>
        {
            Write32(file, 68, 0x00FFFFFF);
            Write32(file, 72, 3);
        },
    };

    [Theory]
    [MemberData(nameof(Damages))]
    public void A_damaged_compound_file_is_refused_with_an_invalid_data_exception(string damage)
    {
        byte[] file = ValidFile();
        Corruptions[damage](file);

        Exception exception = Should.Throw<Exception>(() => ReadEverything(file));

        exception.ShouldBeOfType<InvalidDataException>(damage);
        exception.Message.ShouldContain("sample.msi");
    }

    [Fact]
    public void The_undamaged_file_reads_back_so_each_damage_is_what_is_refused()
    {
        byte[] file = ValidFile();

        var reader = new Compound.CompoundFileReader(new MemoryStream(file), "sample.msi");

        reader.ReadStream("Large").ShouldBe(CompoundFileWriterTests.Bytes(8192, 1));
        reader.ReadStream("Mini").ShouldBe(CompoundFileWriterTests.Bytes(100, 2));
        reader.ReadStream("Empty").ShouldBeEmpty();
    }

    [Fact]
    public void A_version_3_file_ignores_the_high_32_bits_of_every_stream_size()
    {
        byte[] file = ValidFile();
        foreach (string name in new[] { "Large", "Mini", "Empty", "Root Entry" })
        {
            Write32(file, EntryOffset(file, name) + SizeField + 4, 0xDEADBEEF);
        }

        var reader = new Compound.CompoundFileReader(new MemoryStream(file), "sample.msi");

        reader.ReadStream("Large").ShouldBe(CompoundFileWriterTests.Bytes(8192, 1));
        reader.ReadStream("Mini").ShouldBe(CompoundFileWriterTests.Bytes(100, 2));
        reader.ReadStream("Empty").ShouldBeEmpty();
    }

    [Fact]
    public void A_version_3_size_whose_low_32_bits_exceed_its_chain_is_still_refused_whatever_the_high_bits()
    {
        byte[] file = ValidFile();
        SetEntry64(file, "Large", SizeField, 0x1234_0000_0000L + (3 * 8192));

        Should.Throw<InvalidDataException>(() => ReadEverything(file)).Message.ShouldContain("sample.msi");
    }

    [Fact]
    public void A_file_shorter_than_one_sector_after_its_header_is_refused()
    {
        byte[] file = ValidFile()[..(Sector + 100)];

        Should.Throw<InvalidDataException>(() => ReadEverything(file));
    }

    private static byte[] ValidFile() => CompoundFileWriterTests.Write(
    [
        new CompoundStream("Large", CompoundFileWriterTests.Bytes(8192, 1)),
        new CompoundStream("Mini", CompoundFileWriterTests.Bytes(100, 2)),
        new CompoundStream("Empty", Array.Empty<byte>()),
    ]);

    private static void ReadEverything(byte[] file)
    {
        var reader = new Compound.CompoundFileReader(new MemoryStream(file), "sample.msi");
        foreach (string name in reader.StreamNames.ToList())
        {
            reader.ReadStream(name);
        }
    }

    // The DIFAT is declared to start at the sector of the Large stream, whose last id points back to that same sector.
    private static void MakeDifatLoop(byte[] file)
    {
        uint sector = Entry32(file, "Large", StartField);
        int at = (int)(sector + 1) * Sector;
        file.AsSpan(at, Sector).Fill(0xFF);
        Write32(file, at + Sector - 4, sector);
        Write32(file, 68, sector);
        Write32(file, 72, 1000);
    }

    private static int EntryOffset(byte[] file, string name)
    {
        byte[] pattern = Encoding.Unicode.GetBytes(name + "\0");
        int at = file.AsSpan().IndexOf(pattern);
        at.ShouldBeGreaterThan(0, name);
        return at;
    }

    private static uint Entry32(byte[] file, string name, int field) => Read32(file, EntryOffset(file, name) + field);

    private static void SetEntry32(byte[] file, string name, int field, uint value) => Write32(file, EntryOffset(file, name) + field, value);

    private static void SetEntry64(byte[] file, string name, int field, long value) =>
        BinaryPrimitives.WriteInt64LittleEndian(file.AsSpan(EntryOffset(file, name) + field), value);

    // The first FAT sector is in the first header slot; entry n of the FAT is at byte 4n of that sector.
    private static void SetFat(byte[] file, uint sector, uint next) => Write32(file, ((int)(Read32(file, 76) + 1) * Sector) + (4 * (int)sector), next);

    private static void SetMiniFat(byte[] file, uint miniSector, uint next)
    {
        uint miniFat = Read32(file, 60);
        miniFat.ShouldNotBe(Free);
        Write32(file, ((int)(miniFat + 1) * Sector) + (4 * (int)miniSector), next);
    }

    private static uint Read32(byte[] file, int at) => BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at));

    private static void Write32(byte[] file, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), value);
}
