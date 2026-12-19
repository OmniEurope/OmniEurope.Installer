namespace LyraEuropa.Installer.Compound;

/// <summary>The constants of the compound file format (MS-CFB version 3) shared by the writer and its layout.</summary>
internal static class CompoundFormat
{
    public const int SectorSize = 512;
    public const int MiniSectorSize = 64;
    public const int MiniStreamCutoff = 4096;
    public const int MaxNameLength = 31;
    public const int HeaderFatEntries = 109;
    public const int FatEntriesPerSector = SectorSize / 4;
    public const int DifatEntriesPerSector = FatEntriesPerSector - 1;
    public const int DirectoryEntrySize = 128;
    public const uint FreeSector = 0xFFFFFFFF;
    public const uint EndOfChain = 0xFFFFFFFE;
    public const uint FatSector = 0xFFFFFFFD;
    public const uint DifatSector = 0xFFFFFFFC;
    public const uint NoStream = 0xFFFFFFFF;
    public const string RootName = "Root Entry";
}
