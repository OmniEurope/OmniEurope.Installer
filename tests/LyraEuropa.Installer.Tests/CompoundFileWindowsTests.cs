using LyraEuropa.Installer.Compound;
using Shouldly;

namespace LyraEuropa.Installer.Tests;

/// <summary>Windows itself (ole32 structured storage, the component msi.dll builds on) reads the files the managed writer produces.</summary>
public sealed class CompoundFileWindowsTests : IDisposable
{
    private static readonly Guid MsiClass = Guid.Parse("000C1084-0000-0000-C000-000000000046");

    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [WindowsFact]
    public void Windows_reads_every_stream_and_the_class_of_a_file_with_every_size_class()
    {
        CompoundStream[] streams =
        [
            .. Enumerable.Range(0, 40).Select(index => new CompoundStream($"䡀Table{index}", CompoundFileWriterTests.Bytes(index * 131 % 5000, index))),
            new("Empty", Array.Empty<byte>()),
            new("Large", CompoundFileWriterTests.Bytes(300_000, 99)),
        ];

        AssertWindowsReads(streams);
    }

    [WindowsFact]
    public void Windows_reads_a_file_whose_fat_is_listed_by_a_difat_chain()
    {
        AssertWindowsReads([new CompoundStream("Big", CompoundFileWriterTests.Bytes(9 * 1024 * 1024, 5)), new CompoundStream("Small", CompoundFileWriterTests.Bytes(77, 6))]);
    }

    private void AssertWindowsReads(CompoundStream[] streams)
    {
        string path = _temp.Combine("file.cfb");
        File.WriteAllBytes(path, CompoundFileWriterTests.Write(streams));

        (Guid rootClass, IReadOnlyList<(string Name, byte[] Data)> actual) = WindowsStorage.Read(path);

        rootClass.ShouldBe(MsiClass);
        actual.Select(stream => stream.Name).OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe(streams.Select(stream => stream.Name).OrderBy(name => name, StringComparer.Ordinal));
        foreach (CompoundStream expected in streams)
        {
            actual.Single(stream => stream.Name == expected.Name).Data.ShouldBe(expected.Data.ToArray(), expected.Name);
        }
    }
}
