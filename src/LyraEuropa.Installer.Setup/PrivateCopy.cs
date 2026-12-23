using System;
using System.Diagnostics;
using System.IO;

namespace LyraEuropa.Installer.Setup;

/// <summary>
/// The copy of the setup program that runs with administrator rights. The .NET Framework reads
/// <c>&lt;program&gt;.exe.config</c>, which can name code to load before Main, and looks for resource assemblies in the
/// program's folder; Windows looks there for libraries. A downloaded setup shares its folder with every other download,
/// so the elevated instance starts from a new folder: the copy goes in, the current user loses the right to add files
/// there, then the folder is checked to hold this copy and nothing else. That is a hardening, not a boundary against a
/// program already running as that user (see <see cref="PrivateFolder.Seal"/>).
/// </summary>
internal sealed class PrivateCopy : IDisposable
{
    private readonly string _folder;
    private readonly LockedFile _file;

    private PrivateCopy(string folder, LockedFile file)
    {
        _folder = folder;
        _file = file;
    }

    /// <summary>The full path of the copy, under the name of the original (the UAC prompt shows it).</summary>
    public string FilePath => _file.Path;

    /// <summary>Copies <paramref name="setupExecutable"/> alone into a new sealed folder under <paramref name="tempRoot"/> and locks the copy.</summary>
    /// <param name="setupExecutable">The setup to copy.</param>
    /// <param name="tempRoot">The temporary folder the new folder is made in.</param>
    /// <param name="seal">Closes the folder once the copy is in it; null for <see cref="PrivateFolder.Seal"/>.</param>
    /// <exception cref="IOException">The copy failed, or something else was put in the folder.</exception>
    /// <exception cref="InvalidDataException">The copy differs from the original.</exception>
    public static PrivateCopy Create(string setupExecutable, string tempRoot, Action<string>? seal = null)
    {
        string folder = PrivateFolder.Create(tempRoot);
        LockedFile? file = null;
        try
        {
            string path = Path.Combine(folder, Path.GetFileName(setupExecutable));
            byte[] sha256;
            using (var source = new FileStream(setupExecutable, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                sha256 = LockedFile.Sha256(source);
                // A system copy keeps the "downloaded from the Internet" mark: Windows warns as it does for the original.
                File.Copy(setupExecutable, path);
            }

            // A read-only original would give a copy that cannot be deleted afterwards.
            File.SetAttributes(path, FileAttributes.Normal);
            (seal ?? PrivateFolder.Seal)(folder);
            file = LockedFile.Lock(path, sha256);
            // Checked after the seal, so that a file added between the copy and the seal is found here.
            if (Directory.GetFileSystemEntries(folder).Length != 1)
            {
                throw new IOException($"Something was added to the setup folder {folder}: the setup stops.");
            }

            return new PrivateCopy(folder, file);
        }
        catch
        {
            file?.Dispose();
            PrivateFolder.Remove(folder);
            throw;
        }
    }

    /// <summary>How the copy is started with administrator rights (UAC prompt).</summary>
    public ProcessStartInfo StartInfo(string arguments) => new(FilePath, arguments)
    {
        UseShellExecute = true,
        Verb = "runas",
        // Not the current folder, which is usually the one the setup was downloaded to.
        WorkingDirectory = Environment.SystemDirectory,
    };

    /// <summary>Releases the copy, then deletes its folder.</summary>
    public void Dispose()
    {
        _file.Dispose();
        PrivateFolder.Remove(_folder);
    }
}
