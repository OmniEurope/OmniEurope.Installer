using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// Keeps an installation away from the user's own files. Windows Installer replaces a file of the same name whatever it
/// holds, then deletes it with the product; it never touches the other files of the folder.
/// </summary>
internal static class TargetFolder
{
    /// <summary>
    /// The first of <paramref name="files"/> that is already in <paramref name="folder"/> and does not belong to the
    /// installed product, or null. In the folder of the installed product, the files are the ones to update or repair.
    /// </summary>
    /// <param name="folder">Where the product is about to be installed.</param>
    /// <param name="files">The files of the product, relative to that folder.</param>
    /// <param name="isInstalled">Whether a version of the product is installed.</param>
    /// <param name="installedFolder">Its folder; null when unknown (main executable missing or renamed), and nothing is then refused: it may be this one.</param>
    public static string? FileInTheWay(string folder, IEnumerable<string> files, bool isInstalled, string? installedFolder)
    {
        bool own = isInstalled && (installedFolder is null || Same(folder, installedFolder));
        return own ? null : files.Select(file => Path.Combine(folder, file)).FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// The folder to install in when the user picks <paramref name="picked"/>: that folder when it is empty or already
    /// bears the name of the product's own folder, otherwise a folder of that name inside it.
    /// </summary>
    public static string ForPicked(string picked, string productFolder)
    {
        bool root = !InstallChoices.IsUsableInstallFolder(picked);
        bool named = string.Equals(Path.GetFileName(picked.TrimEnd('\\')), productFolder, StringComparison.OrdinalIgnoreCase);
        return !root && (named || IsEmpty(picked)) ? picked : Path.Combine(picked, productFolder);
    }

    private static bool Same(string left, string right) =>
        string.Equals(Path.GetFullPath(left).TrimEnd('\\'), Path.GetFullPath(right).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    // A folder whose content cannot be listed is not known to be empty.
    private static bool IsEmpty(string folder)
    {
        try
        {
            return !Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
