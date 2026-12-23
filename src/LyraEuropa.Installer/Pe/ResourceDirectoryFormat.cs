namespace LyraEuropa.Installer.Pe;

/// <summary>The fixed sizes and flags of the resource directory of a <c>.rsrc</c> section, common to its reader and its writer.</summary>
internal static class ResourceDirectoryFormat
{
    /// <summary>Bytes of a directory header, before its entries.</summary>
    public const int DirectorySize = 16;

    /// <summary>Bytes of one directory entry.</summary>
    public const int EntrySize = 8;

    /// <summary>Bytes of a data entry.</summary>
    public const int DataEntrySize = 16;

    /// <summary>Set on an entry's name when it points to a string, and on its target when it points to a directory.</summary>
    public const uint HighBit = 0x80000000;

    /// <summary>The levels of the tree: type, name, language.</summary>
    public const int ResourceLevels = 3;
}
