using System.IO;

namespace LyraEuropa.Installer.Setup;

/// <summary>The install folder holds a file the installation would replace: found before anything is changed.</summary>
internal sealed class FileInTheWayException : IOException
{
    public FileInTheWayException(string filePath)
        : base($"{filePath} is already there and does not belong to the product: the installation would replace it, so nothing was changed. Choose another folder (INSTALLFOLDER=<folder>), or move this file.")
    {
    }
}
