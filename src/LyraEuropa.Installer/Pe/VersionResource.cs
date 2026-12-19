using System.Buffers.Binary;
using System.Text;

namespace LyraEuropa.Installer.Pe;

/// <summary>
/// The file version of a PE file, read from its <c>VS_VERSION_INFO</c> resource (resource type 16) in managed code, so
/// it works on every operating system and for native files too (the framework's file version reader parses only
/// managed assemblies off Windows). A block of that resource is: length, value length, type (1 text, 0 binary), the
/// key in UTF-16, padding to 4 bytes, the value, padding, then child blocks up to the block's length.
/// </summary>
/// <remarks>
/// <para>
/// The rule is the one the package followed on Windows through <see cref="System.Diagnostics.FileVersionInfo"/>: a file
/// is versioned when it has a version resource, and its version is the numeric file version of the fixed file
/// information (<c>VS_FIXEDFILEINFO</c>), 0.0.0.0 when that structure is missing. FileVersionInfo returns a null
/// <c>FileVersion</c> only for a file without a version resource; with one, it returns the <c>FileVersion</c> string of
/// the first string table it finds (the language and code page of <c>VarFileInfo\Translation</c>, else 040904E4,
/// then 040904B0, 040904E4, 04090000) or an empty string, and the numeric parts always come from the fixed file
/// information. So neither the string tables nor their languages decide the result, and they are not read.
/// </para>
/// <para>
/// When the file holds the version resource in several languages, the neutral one is taken, then English (United
/// States, 1033), then the first in directory order. Windows (FindResource with a neutral language) first tries the
/// user interface languages of the thread, the user and the system before English: on a machine whose interface
/// language is one of the file's other languages, FileVersionInfo can report that language's fixed version. The
/// managed rule does not depend on the build machine; the language variants of one file almost always carry the same
/// fixed version.
/// </para>
/// </remarks>
internal static class VersionResource
{
    private const uint FixedFileInfoSignature = 0xFEEF04BD;
    private const string VersionKey = "VS_VERSION_INFO";
    private const ushort EnglishUnitedStates = 1033;
    private static readonly ResourceId VersionType = ResourceId.OfNumber(16);

    /// <summary>
    /// The four-part file version (the numeric one, from the fixed file information) of the PE file at
    /// <paramref name="path"/>, or null when the file is not a PE file or has no well-formed version resource.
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
        ResourceEntry? entry = name is { } id ? resources.Find(VersionType, id, Language(resources, id)) : null;
        return entry is null ? null : ParseFileVersion(entry.Data);
    }

    /// <summary>The same as <see cref="ReadFileVersion"/> for the bytes of a version resource; null when it is malformed.</summary>
    internal static string? ParseFileVersion(byte[] resource)
    {
        if (!TryReadBlock(resource, 0, resource.Length, out Block root) || root.Key != VersionKey)
        {
            return null;
        }

        (uint ms, uint ls) = FixedVersion(resource, root);
        return $"{ms >> 16}.{ms & 0xFFFF}.{ls >> 16}.{ls & 0xFFFF}";
    }

    // Neutral first, then English (United States), then the first language (Find falls back to the first one).
    private static ushort? Language(ResourceTree resources, ResourceId name) =>
        resources.Languages(VersionType, name).Contains((ushort)0) ? null : EnglishUnitedStates;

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
