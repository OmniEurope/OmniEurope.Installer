using System.Reflection.PortableExecutable;

namespace LyraEuropa.Installer.Pe;

/// <summary>The headers and section table of a PE file (32 or 64 bit), read through the framework's own header parser.</summary>
internal sealed class PeImage
{
    /// <summary>Byte offsets inside the optional header that do not depend on whether the file is PE32 or PE32+.</summary>
    public const int SizeOfInitializedDataField = 8;
    public const int SizeOfImageField = 56;
    public const int SizeOfHeadersField = 60;
    public const int CheckSumField = 64;

    private const int Pe32DataDirectories = 96;
    private const int Pe32PlusDataDirectories = 112;
    private const int ResourceDirectoryIndex = 2;
    private const int CertificateDirectoryIndex = 4;
    private const int DebugDirectoryIndex = 6;
    private const int DataDirectorySize = 8;

    private PeImage(PEHeaders headers, string description)
    {
        Headers = headers;
        Description = description;
    }

    /// <summary>The parsed headers.</summary>
    public PEHeaders Headers { get; }

    /// <summary>How the file is named in messages.</summary>
    public string Description { get; }

    /// <summary>File offset of the optional header.</summary>
    public int OptionalHeaderOffset => Headers.PEHeaderStartOffset;

    /// <summary>
    /// The number of entries of the data directory table (<c>NumberOfRvaAndSizes</c>). An entry past that count does not
    /// exist: its bytes belong to whatever follows the optional header, so it is neither read nor written.
    /// </summary>
    public int DataDirectoryCount => Headers.PEHeader!.NumberOfRvaAndSizes;

    /// <summary>Whether the file has the resource and certificate entries (indexes 2 and 4) a resource rewrite patches.</summary>
    public bool HasCertificateDirectory => DataDirectoryCount > CertificateDirectoryIndex;

    /// <summary>Whether the file has the debug directory entry (index 6).</summary>
    public bool HasDebugDirectory => DataDirectoryCount > DebugDirectoryIndex;

    /// <summary>File offset of the data directory table.</summary>
    public int DataDirectoryOffset => OptionalHeaderOffset + (Headers.PEHeader!.Magic == PEMagic.PE32Plus ? Pe32PlusDataDirectories : Pe32DataDirectories);

    /// <summary>File offset of the resource entry of the data directory table.</summary>
    public int ResourceDirectoryOffset => DataDirectoryOffset + (8 * ResourceDirectoryIndex);

    /// <summary>File offset of the certificate entry of the data directory table (its address is a file offset, not an RVA).</summary>
    public int CertificateDirectoryOffset => DataDirectoryOffset + (8 * CertificateDirectoryIndex);

    /// <summary>File offset of the section table.</summary>
    public int SectionTableOffset => OptionalHeaderOffset + Headers.CoffHeader!.SizeOfOptionalHeader;

    /// <summary>The address and size of the resource directory (0, 0 when the file has no resources or no such entry).</summary>
    public (uint Rva, uint Size) ResourceDirectory
    {
        get
        {
            if (DataDirectoryCount <= ResourceDirectoryIndex)
            {
                return (0, 0);
            }

            var directory = Headers.PEHeader!.ResourceTableDirectory;
            return ((uint)directory.RelativeVirtualAddress, (uint)directory.Size);
        }
    }

    /// <summary>Reads the headers of the PE file in <paramref name="stream"/> (from its start).</summary>
    /// <exception cref="InvalidDataException">The stream is not a PE file.</exception>
    public static PeImage Parse(Stream stream, string description)
    {
        stream.Position = 0;
        try
        {
            var headers = new PEHeaders(stream);
            if (headers.PEHeader is null || headers.CoffHeader is null)
            {
                throw new InvalidDataException($"{description} is not a PE executable.");
            }

            var image = new PeImage(headers, description);
            return (long)image.DataDirectoryOffset + ((long)DataDirectorySize * (uint)image.DataDirectoryCount) <= image.SectionTableOffset
                ? image
                : throw new InvalidDataException($"{description} declares {(uint)image.DataDirectoryCount} data directories, more than its optional header holds.");
        }
        catch (BadImageFormatException exception)
        {
            throw new InvalidDataException($"{description} is not a PE executable: {exception.Message}", exception);
        }
    }

    /// <summary>The section whose address range holds <paramref name="rva"/>, or null.</summary>
    public SectionHeader? SectionAt(uint rva)
    {
        foreach (SectionHeader section in Headers.SectionHeaders)
        {
            uint size = Math.Max((uint)section.VirtualSize, (uint)section.SizeOfRawData);
            if (rva >= (uint)section.VirtualAddress && rva < (uint)section.VirtualAddress + size)
            {
                return section;
            }
        }

        return null;
    }
}
