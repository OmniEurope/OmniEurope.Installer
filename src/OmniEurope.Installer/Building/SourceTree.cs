using System.IO.Enumeration;

namespace OmniEurope.Installer.Building;

/// <summary>
/// The files of a published folder, in a stable order (ordinal, case-insensitive). Relative paths use '\', the
/// separator of the MSI tables, whatever the build machine's separator is.
/// </summary>
internal static class SourceTree
{
    public const char Separator = '\\';

    public static IReadOnlyList<SourceFile> Collect(string root, IReadOnlyList<string> excludedPatterns)
    {
        if (!Directory.Exists(root))
        {
            throw new DirectoryNotFoundException($"Published folder not found: {root}");
        }

        string fullRoot = Path.GetFullPath(root);
        var files = Directory.EnumerateFiles(fullRoot, "*", SearchOption.AllDirectories)
            .Where(path => !IsExcluded(Path.GetFileName(path), excludedPatterns))
            .Select(path => new FileInfo(path))
            .Select(info => new SourceFile(ToMsiPath(Path.GetRelativePath(fullRoot, info.FullName)), info.FullName, info.Length))
            .OrderBy(file => file.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (files.Count == 0)
        {
            throw new InvalidOperationException($"No file to install in {root}.");
        }

        return files;
    }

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

    private static bool IsExcluded(string fileName, IReadOnlyList<string> patterns) =>
        patterns.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, fileName, ignoreCase: true));
}
