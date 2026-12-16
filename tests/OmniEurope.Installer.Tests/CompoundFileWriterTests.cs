using OmniEurope.Installer.Compound;
using Shouldly;

namespace OmniEurope.Installer.Tests;

/// <summary>
/// The managed compound file writer is platform independent: these tests run on Linux as well, against the strict
/// <see cref="CompoundFileReader"/>; <see cref="CompoundFileWindowsTests"/> has Windows itself read the same files.
/// </summary>
public sealed class CompoundFileWriterTests
{
    private static readonly Guid MsiClass = Guid.Parse("000C1084-0000-0000-C000-000000000046");

    internal static byte[] Bytes(int length, int seed)
    {
        byte[] data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    internal static byte[] Write(IReadOnlyList<CompoundStream> streams)
    {
        using var output = new MemoryStream();
        CompoundFileWriter.Write(output, streams, MsiClass);
        return output.ToArray();
    }

    [Fact]
    public void Streams_of_every_size_class_round_trip_with_the_root_class()
    {
        CompoundStream[] streams =
        [
            new("Empty", Array.Empty<byte>()),
            new("One", Bytes(1, 1)),
            new("Mini63", Bytes(63, 2)),
            new("Mini64", Bytes(64, 3)),
            new("Mini65", Bytes(65, 4)),
            new("Mini4095", Bytes(4095, 5)),
            new("Large4096", Bytes(4096, 6)),
            new("Large4097", Bytes(4097, 7)),
            new("Large511K", Bytes(511 * 1024, 8)),
            new("Ünïcode€", Bytes(10, 9)),
        ];

        var reader = new CompoundFileReader(Write(streams));

        reader.RootClass.ShouldBe(MsiClass);
        reader.Streams().Select(stream => stream.Name).OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe(streams.Select(stream => stream.Name).OrderBy(name => name, StringComparer.Ordinal));
        foreach ((string name, byte[] data) in reader.Streams())
        {
            data.ShouldBe(streams.Single(stream => stream.Name == name).Data.ToArray(), name);
        }
    }

    [Fact]
    public void A_file_without_streams_is_a_valid_empty_storage()
    {
        var reader = new CompoundFileReader(Write([]));

        reader.Streams().ShouldBeEmpty();
        reader.RootClass.ShouldBe(MsiClass);
    }

    [Fact]
    public void The_directory_is_a_red_black_tree_whatever_the_number_of_streams()
    {
        for (int count = 1; count <= 70; count++)
        {
            CompoundStream[] streams = [.. Enumerable.Range(0, count).Select(index => new CompoundStream($"Stream{index * 7 % 1000}x", Bytes(index % 90, index)))];

            var reader = new CompoundFileReader(Write(streams));

            reader.CheckTree().ShouldBeGreaterThan(0, $"{count} streams");
            reader.Streams().Count.ShouldBe(count);
        }
    }

    [Fact]
    public void A_file_needing_more_than_109_fat_sectors_chains_its_difat()
    {
        // 9 MiB is 18432 sectors: 144 FAT sectors, so 35 of them are listed by a DIFAT sector.
        byte[] big = Bytes(9 * 1024 * 1024, 11);

        var reader = new CompoundFileReader(Write([new CompoundStream("Big", big), new CompoundStream("Small", Bytes(100, 12))]));

        reader.Streams().Single(stream => stream.Name == "Big").Data.ShouldBe(big);
        reader.Streams().Single(stream => stream.Name == "Small").Data.Length.ShouldBe(100);
    }

    [Fact]
    public void The_output_is_deterministic()
    {
        CompoundStream[] streams = [new("B", Bytes(5000, 1)), new("A", Bytes(50, 2))];

        Write(streams).ShouldBe(Write([streams[1], streams[0]]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("a!b")]
    [InlineData("0123456789012345678901234567890X")]
    public void A_stream_name_the_format_cannot_hold_is_refused(string name)
    {
        Should.Throw<ArgumentException>(() => Write([new CompoundStream(name, Bytes(1, 1))])).Message.ShouldContain("not a valid stream name");
    }

    [Fact]
    public void Two_names_that_differ_only_by_case_are_refused()
    {
        Should.Throw<ArgumentException>(() => Write([new CompoundStream("Table", Bytes(1, 1)), new CompoundStream("TABLE", Bytes(1, 2))]))
            .Message.ShouldContain("used twice");
    }
}
