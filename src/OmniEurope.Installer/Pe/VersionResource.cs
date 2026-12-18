using System.Buffers.Binary;
using System.Text;

namespace OmniEurope.Installer.Pe;

/// <summary>
/// The file version of a PE file, read from its <c>VS_VERSION_INFO</c> resource (resource type 16) in managed code, so
/// it works on every operating system and for native files too (the framework's file version reader parses only
/// managed assemblies off Windows). A block of that resource is: length, value length, type (1 text, 0 binary), the
/// key in UTF-16, padding to 4 bytes, the value, padding, then child blocks up to the block's length.
/// </summary>
internal static class VersionResource
{
    private const uint FixedFileInfoSignature = 0xFEEF04BD;
    private const string VersionKey = "VS_VERSION_INFO";
    private const string StringFileInfo = "StringFileInfo";
    private const string FileVersionName = "FileVersion";
    private static readonly ResourceId VersionType = ResourceId.OfNumber(16);

    /// <summary>
    /// The four-part file version (the numeric one, from the fixed file information) of the PE file at
    /// <paramref name="path"/>, or null when the file is not a PE file or its version resource has no
    /// <c>FileVersion</c> string (the rule of <see cref="System.Diagnostics.FileVersionInfo"/> on Windows).
    /// </summary>
    public static string? ReadFileVersion(string path)
    {
        ResourceTree resources;
        try
        {
            resources = PeResourceReader.ReadFile(path);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        ResourceId? name = resources.Names(VersionType).Cast<ResourceId?>().FirstOrDefault();
        ResourceEntry? entry = name is { } id ? resources.Find(VersionType, id) : null;
        return entry is null ? null : ParseFileVersion(entry.Data);
    }

    /// <summary>The same as <see cref="ReadFileVersion"/> for the bytes of a version resource; null when it is malformed.</summary>
    internal static string? ParseFileVersion(byte[] resource)
    {
        if (!TryReadBlock(resource, 0, resource.Length, out Block root) || root.Key != VersionKey)
        {
            return null;
        }

        bool hasFileVersion = Children(resource, root)
            .Where(block => block.Key == StringFileInfo)
            .SelectMany(block => Children(resource, block))
            .SelectMany(table => Children(resource, table))
            .Any(entry => entry.Key == FileVersionName);
        if (!hasFileVersion)
        {
            return null;
        }

        (uint ms, uint ls) = FixedVersion(resource, root);
        return $"{ms >> 16}.{ms & 0xFFFF}.{ls >> 16}.{ls & 0xFFFF}";
    }

    private static (uint Ms, uint Ls) FixedVersion(byte[] resource, Block root)
    {
        // VS_FIXEDFILEINFO: signature, structure version, then the file version (most, least significant 32 bits).
        if (root.ValueLength < 16 || root.ValueOffset + 16 > resource.Length
            || BinaryPrimitives.ReadUInt32LittleEndian(resource.AsSpan(root.ValueOffset)) != FixedFileInfoSignature)
        {
            return (0, 0);
        }

        return (BinaryPrimitives.ReadUInt32LittleEndian(resource.AsSpan(root.ValueOffset + 8)), BinaryPrimitives.ReadUInt32LittleEndian(resource.AsSpan(root.ValueOffset + 12)));
    }

    private static IEnumerable<Block> Children(byte[] resource, Block parent)
    {
        int offset = Align4(parent.ValueOffset + parent.ValueLength);
        while (offset + 6 <= parent.End && TryReadBlock(resource, offset, parent.End, out Block child))
        {
            yield return child;
            offset = Align4(child.End);
        }
    }

    private static bool TryReadBlock(byte[] resource, int offset, int limit, out Block block)
    {
        block = default;
        if (offset + 6 > limit)
        {
            return false;
        }

        int length = BinaryPrimitives.ReadUInt16LittleEndian(resource.AsSpan(offset));
        int valueLength = BinaryPrimitives.ReadUInt16LittleEndian(resource.AsSpan(offset + 2));
        int type = BinaryPrimitives.ReadUInt16LittleEndian(resource.AsSpan(offset + 4));
        int end = offset + length;
        if (length < 6 || end > limit)
        {
            return false;
        }

        int keyEnd = offset + 6;
        while (keyEnd + 2 <= end && BinaryPrimitives.ReadUInt16LittleEndian(resource.AsSpan(keyEnd)) != 0)
        {
            keyEnd += 2;
        }

        if (keyEnd + 2 > end)
        {
            return false;
        }

        string key = Encoding.Unicode.GetString(resource, offset + 6, keyEnd - offset - 6);
        int valueOffset = Align4(keyEnd + 2 - offset) + offset;
        int valueBytes = type == 1 ? valueLength * 2 : valueLength;
        if (valueOffset > end)
        {
            return false;
        }

        // Some tools write the byte count where the format says characters: the value is clamped to the block.
        block = new Block(key, valueOffset, Math.Min(valueBytes, end - valueOffset), end);
        return true;
    }

    private static int Align4(int value) => (value + 3) & ~3;

    private readonly record struct Block(string Key, int ValueOffset, int ValueLength, int End);
}
