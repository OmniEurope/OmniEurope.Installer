namespace LyraEuropa.Installer.Building;

/// <summary>
/// Relative paths as the MSI tables write them: '\' separators, whatever the build machine's separator is.
/// </summary>
internal static class MsiPath
{
    public const char Separator = '\\';

    /// <summary>A relative path of the build machine with '\' separators.</summary>
    public static string ToMsiPath(string relativePath) =>
        Path.DirectorySeparatorChar == Separator ? relativePath : relativePath.Replace(Path.DirectorySeparatorChar, Separator);

    /// <summary>The folder part of a '\'-separated relative path, empty for a file of the root.</summary>
    public static string ParentOf(string msiPath)
    {
        int last = msiPath.LastIndexOf(Separator);
        return last < 0 ? string.Empty : msiPath[..last];
    }

    /// <summary>The last segment of a '\'-separated relative path.</summary>
    public static string NameOf(string msiPath) => msiPath[(msiPath.LastIndexOf(Separator) + 1)..];
}
