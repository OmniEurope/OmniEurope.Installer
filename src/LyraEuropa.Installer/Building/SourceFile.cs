namespace LyraEuropa.Installer.Building;

/// <summary>A published file, its path relative to the published folder using '\' separators on every platform.</summary>
internal sealed record SourceFile(string RelativePath, string FullPath, long Length)
{
    public string RelativeDirectory => MsiPath.ParentOf(RelativePath);

    public string Name => MsiPath.NameOf(RelativePath);
}
