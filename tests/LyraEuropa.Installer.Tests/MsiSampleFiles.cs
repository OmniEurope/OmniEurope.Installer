namespace LyraEuropa.Installer.Tests;

/// <summary>A temporary folder holding the two binary files that <see cref="MsiSampleData"/> puts in a database.</summary>
internal sealed class MsiSampleFiles : IDisposable
{
    public MsiSampleFiles()
    {
        Icon = Temp.WriteFile("icon.bin", CompoundFileWriterTests.Bytes(6_000, 1));
        Cabinet = Temp.WriteFile("product.cab", CompoundFileWriterTests.Bytes(20_000, 2));
    }

    public TempFolder Temp { get; } = new();

    public string Icon { get; }

    public string Cabinet { get; }

    public void Dispose() => Temp.Dispose();
}
