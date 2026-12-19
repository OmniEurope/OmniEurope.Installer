namespace LyraEuropa.Installer.Pe;

/// <summary>The data of one resource: its bytes (read from the file only when asked for) and its code page.</summary>
internal sealed class ResourceEntry
{
    private readonly Func<byte[]>? _load;
    private byte[]? _data;

    private ResourceEntry(uint codePage, byte[]? data, Func<byte[]>? load)
    {
        CodePage = codePage;
        _data = data;
        _load = load;
    }

    /// <summary>The code page recorded with the data.</summary>
    public uint CodePage { get; }

    /// <summary>The bytes of the resource, loaded on first use.</summary>
    public byte[] Data => _data ??= _load!();

    /// <summary>An entry holding <paramref name="data"/>.</summary>
    public static ResourceEntry FromBytes(byte[] data, uint codePage = 0) => new(codePage, data, null);

    /// <summary>An entry whose bytes <paramref name="load"/> reads when first needed.</summary>
    public static ResourceEntry Deferred(uint codePage, Func<byte[]> load) => new(codePage, null, load);
}
